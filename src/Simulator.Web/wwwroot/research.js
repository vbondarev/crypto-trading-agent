(() => {
  const root = document.getElementById('sol-research-ui');
  const find = (selector) => root.querySelector(selector);
  const form = find('#sol-setup');
  const promptToggle = find('#sol-prompt-toggle');
  const promptText = find('#sol-prompt');
  const catalog = find('#sol-catalog');
  const filters = find('#sol-catalog-filters');
  const catalogTitle = find('#sol-catalog-title');
  const catalogMeta = find('#sol-catalog-meta');
  const catalogBack = find('#sol-catalog-back');
  const researchSettings = { totalAgents: 4, maxConcurrentAgents: 3 };
  const archiveRanges = [
    ['trades', 'Сделки', 'descending'], ['net', 'Закрытый P&L', 'descending'], ['dd', 'Просадка', 'ascending'],
  ].map(([metric, label, defaultDirection]) => ({
    metric, label, defaultDirection, sort: find(`[data-archive-sort="${metric}"]`),
    min: find(`#sol-archive-${metric}-min`), max: find(`#sol-archive-${metric}-max`),
    trigger: find(`#sol-archive-${metric}-trigger`), popover: find(`#sol-archive-${metric}-filter`),
    clear: find(`#sol-archive-${metric}-clear`),
  }));
  let archiveSort = { metric: 'net', direction: 'descending' };
  let openArchiveRange = null;
  const stages = [...root.querySelectorAll('#sol-stages li')];
  const stageLabels = ['Подготовка данных', 'Локальный бэктест', 'Расчёт метрик', 'Подготовка отчёта'];
  const shortDate = (value) => value ? value.slice(0, 10).split('-').reverse().join('.') + ' ' + value.slice(11, 16) : '—';
  const snapshot = createDemo();
  const velesChecks = new Map(Object.entries(snapshot.veles));
  const storageKey = 'crypto-trading-agent:landing-demo:v1';
  const packages = new Map(snapshot.packages.map((item) => [item.id, item]));
  const stored = readBrowserState();
  for (const item of Array.isArray(stored.packages) ? stored.packages : []) {
    if (item && /^\d{3,}$/.test(item.id) && !packages.has(item.id)) {
      packages.set(item.id, { ...item, status: item.status === 'running' ? 'interrupted' : 'demo-complete' });
    }
  }
  let selectedPackageId = packages.has(stored.selectedPackageId) ? stored.selectedPackageId : snapshot.packages[0].id;
  const verification = new Map(snapshot.initialVerification.map((id) => [id, 'checked']));
  for (const [id, status] of Array.isArray(stored.verification) ? stored.verification : []) {
    verification.set(id, status);
  }
  const decimal = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 12 });
  const feeDecimals = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 3, maximumFractionDigits: 12 });
  const percent = (value) => `${value < 0 ? '−' : ''}${decimal.format(Math.abs(value) * 100)}%`;
  const results = snapshot.strategies.map((strategy) => {
    const { grid, exit } = strategy.config;
    const pkg = packages.get(strategy.packageId);
    return {
      ...strategy, runId: `${pkg.id}-${strategy.id}`, symbol: pkg.symbol, side: pkg.side, dates: periodLabel(pkg),
      grid: `${strategy.mode} · ордеров: ${grid.offsets.length}`,
      exit: exit.kind === 'fixed' ? `Фиксированный тейк ${percent(exit.pnl)}` : `Сигнальный тейк от ${percent(exit.pnl)}`,
    };
  });
  const strategies = new Map(results.map((strategy) => [strategy.runId, strategy]));
  const number = new Intl.NumberFormat('ru-RU', { minimumFractionDigits:2, maximumFractionDigits:2 });
  const money = (value) => (value < 0 ? '−' : '') + number.format(Math.abs(value));
  const resultSorters = {
    id: (a, b) => a.id.localeCompare(b.id),
    net: (a, b) => b.local.net - a.local.net,
    dd: (a, b) => a.local.dd - b.local.dd,
  };
  let catalogPage = 1;
  let lastCatalogStrategy = null;
  let expandedStrategy = null;
  let demo = null;
  let timer;

  function readBrowserState() {
    try { return JSON.parse(localStorage.getItem(storageKey)) || {}; }
    catch { return {}; }
  }

  function saveBrowserState() {
    try {
      localStorage.setItem(storageKey, JSON.stringify({
        selectedPackageId, verification: [...verification],
        packages: [...packages.values()].filter((item) => item.status !== 'ready'),
      }));
    } catch { /* The open page remains usable when browser storage is unavailable. */ }
  }

  function periodLabel({ start, end }) {
    const from = shortDate(start);
    const to = shortDate(end);
    return from.slice(-5) === to.slice(-5)
      ? `${from.slice(0, -6)} — ${to.slice(0, -6)} · ${to.slice(-5)} МСК`
      : `${from} — ${to} МСК`;
  }

  function packageResults() {
    return results.filter((result) => result.packageId === selectedPackageId);
  }

  function showSelectedPackage() {
    const pkg = packages.get(selectedPackageId);
    const selector = find('#sol-package-select');
    selector.replaceChildren(...[...packages.values()].map((item) => new Option(
      `${item.id} · ${item.symbol} ${item.side}`, item.id, false, item.id === selectedPackageId,
    )));
    find('#sol-package-caption').textContent = `${pkg.symbol} ${pkg.side} · Bybit USDT-M · ${periodLabel(pkg)}`;
    const status = find('#sol-package-status');
    status.hidden = pkg.status === 'ready';
    status.textContent = ({
      running: 'Демонстрация расчёта идёт. Результаты этого пакета появятся после получения отчёта симулятора.',
      'demo-complete': 'Демонстрация завершена. Для этого пакета локальный отчёт ещё не сформирован.',
      interrupted: 'Сеанс демонстрации прерван при закрытии или обновлении страницы. Локального отчёта для этого пакета нет.',
    })[pkg.status] || '';
    find('#sol-package-results').hidden = pkg.status !== 'ready';
    drawArchiveSummary();
    drawResults();
  }

  function selectPackage(id) {
    if (!packages.has(id)) return;
    selectedPackageId = id;
    expandedStrategy = null;
    archiveRanges.forEach(clearArchiveRange);
    showSelectedPackage();
    saveBrowserState();
  }

  function getValues() {
    return {
      ...Object.fromEntries(new FormData(form)),
      agents: String(researchSettings.totalAgents),
      slots: String(researchSettings.maxConcurrentAgents),
    };
  }

  function updatePrompt() {
    const p = getValues();
    const slotCount = Math.min(Number(p.agents), Number(p.slots));
    form.elements.capital.setCustomValidity(Number(p.capital) < Number(p.deposit) ? 'Капитал должен покрывать депозит бота.' : '');
    form.elements.end.setCustomValidity(p.start && p.end && p.start >= p.end ? 'Окончание должно быть позже начала бэктеста.' : '');
    if (!demo) {
      find('#sol-run-caption').textContent = 'Демонстрация очереди · ' + (p.symbol.toUpperCase() || '—') + ' ' + p.side;
      find('#sol-slots').textContent = 'Агенты: ' + (p.agents || '—') + ' · одновременно до ' + slotCount;
    }
    promptText.textContent = `${p.symbol.toUpperCase() || '—'} ${p.side} · Bybit Futures USDT-M\n\nДепозит ${p.deposit || '—'} USDT, капитал ${p.capital || '—'} USDT, плечо ${p.leverage}×, маржа ${p.margin}, реинвест ${p.reinvest || '—'}%.\n\nПериод локального бэктеста: ${shortDate(p.start)} → ${shortDate(p.end)} МСК. Профиль исполнения: Veles, «Полная свеча».\n\nАгентов: ${p.agents || '—'}. Одновременно: ${slotCount}. Сохрани настройки, сделки и метрики локального теста.`;
  }

  function makeDemo(values) {
    const id = String(Math.max(...Array.from(packages.keys(), Number)) + 1).padStart(3, '0');
    const pkg = { ...values, id, symbol: values.symbol.toUpperCase(), status: 'running' };
    packages.set(id, pkg);
    return {
      packageId: id,
      agents: Number(values.agents),
      slots: Math.min(Number(values.slots), Number(values.agents)),
      tick: 0,
      active: true,
    };
  }

  function showProgress() {
    const { packageId, agents, slots, tick } = demo;
    const pkg = packages.get(packageId);
    const workTicks = Math.ceil(agents / slots) * 2;
    const phase = tick === 0 ? 0 : tick <= workTicks ? 1 : tick === workTicks + 1 ? 2 : tick === workTicks + 2 ? 3 : 4;
    const finished = phase === 4;
    const stateLabel = finished ? 'Демо завершено' : stageLabels[phase];
    find('#sol-run-caption').textContent = `Пакет ${packageId} · ${pkg.symbol} ${pkg.side} · ${periodLabel(pkg)}`;
    const settings = find('#sol-run-settings');
    settings.hidden = false;
    settings.textContent = `Депозит ${pkg.deposit} USDT · капитал ${pkg.capital} USDT · плечо ${pkg.leverage}× · ${pkg.margin} · реинвест ${pkg.reinvest}%`;
    const batchStatus = find('#sol-batch-status');
    batchStatus.textContent = stateLabel;
    batchStatus.classList.remove('neutral');
    batchStatus.classList.toggle('done', finished);
    stages.forEach((item, index) => {
      const completed = finished || index < phase;
      const current = !finished && index === phase;
      item.classList.toggle('complete', completed);
      if (current) item.setAttribute('aria-current', 'step');
      else item.removeAttribute('aria-current');
      item.firstElementChild.textContent = completed ? '✓' : current ? '●' : '○';
    });

    const wave = Math.floor(Math.max(0, tick - 1) / 2);
    let running = 0;
    let queued = 0;
    const rows = Array.from({ length: agents }, (_, index) => {
      const agent = String(12 + index).padStart(3, '0');
      const work = Math.floor(index / slots);
      const waiting = phase === 0 || (phase === 1 && work > wave);
      const runningTest = phase === 1 && work === wave;
      const status = waiting ? 'В очереди' : runningTest ? 'В работе' : finished ? 'Готово' : 'Рассчитано';
      const detail = waiting ? 'Ожидает свободного слота' : runningTest ? (tick % 2 === 1 ? 'Проверка настроек' : 'Расчёт сделок') : finished ? 'Демонстрация завершена' : 'Этап расчёта завершён';
      if (waiting) queued += 1;
      if (runningTest) running += 1;
      return `<li><div><strong>Агент ${agent}</strong><span class="quiet">${detail}</span></div><span class="chip ${waiting ? 'neutral' : runningTest ? '' : 'done'}">${status}</span></li>`;
    });
    find('#sol-agents').innerHTML = rows.join('');
    find('#sol-slots').textContent = phase <= 1 ? `${running} из ${slots} слотов занято · ${queued} в очереди` : `${agents} завершили расчёт`;
    if (finished) {
      demo.active = false;
      pkg.status = 'demo-complete';
      if (selectedPackageId === packageId) showSelectedPackage();
      saveBrowserState();
    }
  }

  const oppositeDirection = (direction) => direction === 'ascending' ? 'descending' : 'ascending';

  function nextArchiveDirection({ metric, defaultDirection }) {
    return archiveSort.metric === metric ? oppositeDirection(archiveSort.direction) : defaultDirection;
  }

  function updateArchiveSort() {
    for (const column of archiveRanges) {
      const { metric, label, sort } = column;
      const heading = sort.closest('th');
      const active = metric === archiveSort.metric;
      if (active) heading.setAttribute('aria-sort', archiveSort.direction);
      else heading.removeAttribute('aria-sort');
      sort.querySelector('.archive-sort-arrow').textContent = active
        ? archiveSort.direction === 'ascending' ? '↑' : '↓'
        : '↕';
      const next = nextArchiveDirection(column) === 'ascending' ? 'по возрастанию' : 'по убыванию';
      const action = `${label} · сортировать ${next}`;
      sort.setAttribute('aria-label', action);
      sort.title = action;
    }
  }

  function rangeLabel(lower, upper) {
    const formatBound = (value) => decimal.format(value).replace('-', '−');
    if (Number.isNaN(lower)) return `≤ ${formatBound(upper)}`;
    if (Number.isNaN(upper)) return `≥ ${formatBound(lower)}`;
    return `${formatBound(lower)} … ${formatBound(upper)}`;
  }

  function filterArchive() {
    const ranges = archiveRanges.map(({ metric, label, min, max, trigger }) => {
      const lower = min.valueAsNumber;
      const upper = max.valueAsNumber;
      const reversed = lower > upper;
      const active = min.value !== '' || max.value !== '' || !min.validity.valid || !max.validity.valid;
      min.setAttribute('aria-invalid', String(!min.validity.valid || reversed));
      max.setAttribute('aria-invalid', String(!max.validity.valid || reversed));
      const problem = reversed ? 'значение «От» больше значения «До»'
        : !min.validity.valid || !max.validity.valid ? 'недопустимое число' : '';
      const caption = problem ? 'Ошибка' : active ? rangeLabel(lower, upper) : '';
      const description = `Диапазон · ${label}${active ? `, ${problem || caption}` : ''}`;
      const captionElement = trigger.querySelector('.archive-filter-caption');
      captionElement.hidden = !active;
      captionElement.textContent = caption;
      trigger.classList.toggle('is-filtered', active);
      trigger.setAttribute('aria-label', description);
      trigger.title = description;
      return { metric, lower, upper, active, problem: problem ? `${label} — ${problem}.` : '' };
    });
    const problems = ranges.map((r) => r.problem).filter(Boolean);
    const available = packageResults();
    const matched = problems.length ? [] : available.filter((result) => ranges.every(({ metric, lower, upper }) => {
      const value = metric === 'trades' ? result.local.trades : Number(result.local[metric].toFixed(2));
      return (Number.isNaN(lower) || value >= lower) && (Number.isNaN(upper) || value <= upper);
    }));
    const count = find('#sol-archive-count');
    const hasDemo = matched.some((result) => result.demo);
    const hasExample = matched.some((result) => result.archiveExample);
    count.textContent = problems.join(' ') || `Показано: ${matched.length} из ${available.length}${hasDemo ? ' · включает демо' : ''}${hasExample ? ' · есть проверочный прогон' : ''}`;
    count.classList.toggle('field-difference', problems.length > 0);
    find('#sol-archive-reset').hidden = !ranges.some((range) => range.active);
    return { matched, invalid: problems.length > 0 };
  }

  function clearArchiveRange({ min, max }) {
    min.value = '';
    max.value = '';
  }

  function positionArchiveFilter() {
    if (!openArchiveRange) return;
    const { trigger, popover } = openArchiveRange;
    const anchor = trigger.getBoundingClientRect();
    const scroll = find('#sol-archive-scroll').getBoundingClientRect();
    const viewport = window.visualViewport;
    const gap = 8;
    const leftEdge = viewport?.offsetLeft ?? 0;
    const topEdge = viewport?.offsetTop ?? 0;
    const rightEdge = leftEdge + (viewport?.width ?? document.documentElement.clientWidth);
    const bottomEdge = topEdge + (viewport?.height ?? document.documentElement.clientHeight);
    if (anchor.right <= scroll.left || anchor.left >= scroll.right || anchor.bottom <= topEdge || anchor.top >= bottomEdge) {
      popover.hidePopover();
      return;
    }
    const width = popover.offsetWidth;
    const height = popover.offsetHeight;
    const below = trigger.closest('th').getBoundingClientRect().bottom + gap;
    const above = anchor.top - height - gap;
    const left = Math.max(leftEdge + gap, Math.min(anchor.right - width, rightEdge - width - gap));
    const top = below + height <= bottomEdge - gap ? below : Math.max(topEdge + gap, above);
    popover.style.left = `${left}px`;
    popover.style.top = `${top}px`;
    popover.toggleAttribute('data-positioned', true);
  }

  function archiveRecordLabel(strategy) {
    return strategy.demo ? 'Демонстрационные данные' : strategy.archiveExample ? 'Проверочный прогон' : '';
  }

  function drawArchiveSummary() {
    const available = packageResults();
    const ranked = available.slice().sort((a, b) => resultSorters.net(a, b) || resultSorters.id(a, b));
    find('#sol-local-count').textContent = available.length;
    find('#sol-deal-count').textContent = available.reduce((total, result) => total + result.local.trades, 0);
    find('#sol-verified-total').textContent = available.length;
    find('#sol-verified-count').textContent = available.filter(hasSavedVerification).length;
    [['max', ranked[0]], ['min', ranked.at(-1)]].forEach(([key, strategy]) => {
      const button = find(`#sol-net-${key}`);
      const net = strategy?.local.net;
      button.textContent = strategy ? money(net) : '—';
      button.disabled = !strategy;
      button.classList.toggle('loss', net < 0);
      button.classList.toggle('profit', net > 0);
      if (!strategy) {
        delete button.dataset.openCatalog;
        button.removeAttribute('aria-label');
        return;
      }
      button.dataset.openCatalog = strategy.runId;
      button.setAttribute('aria-label', `${button.textContent} USDT, открыть стратегию ${strategy.id}`);
    });
  }

  function drawResults() {
    const { metric, direction } = archiveSort;
    const order = direction === 'ascending' ? 1 : -1;
    updateArchiveSort();
    const { matched, invalid } = filterArchive();
    if (expandedStrategy && !matched.some((row) => row.runId === expandedStrategy)) expandedStrategy = null;
    const body = find('#sol-results');
    if (!matched.length) {
      body.innerHTML = `<tr><td class="quiet" colspan="4">${invalid ? 'Проверьте диапазоны фильтров.' : 'По этим диапазонам стратегий нет.'}</td></tr>`;
      return;
    }
    matched.sort((a, b) => order * (a.local[metric] - b.local[metric]) || resultSorters.id(a, b));
    body.innerHTML = matched.map((r) => {
      const expanded = r.runId === expandedStrategy;
      return `
        <tr class="${expanded ? 'selected' : ''}">
          <td><button type="button" data-strategy="${r.runId}" aria-controls="sol-detail-${r.runId}" aria-expanded="${expanded}" aria-label="${r.demo || !r.agent ? r.title : `Агент ${r.agent}, вариант ${r.version}, ${r.title}`}"><span class="strategy-marker" aria-hidden="true"></span>${r.demo || !r.agent ? r.title : `${r.agent} · ${r.title}`}</button><div class="quiet">${archiveRecordLabel(r) || (r.agent ? `Вариант ${r.version}` : r.id)} · ${r.grid}</div></td>
          <td>${r.local.trades}</td><td class="${r.local.net < 0 ? 'loss' : ''}">${money(r.local.net)}</td><td>${money(r.local.dd)}</td>
        </tr>
        <tr class="strategy-detail" id="sol-detail-${r.runId}"${expanded ? '' : ' hidden'}>
          <td colspan="4">
            <dl class="detail-fields">
              <div><dt>Вход</dt><dd>${r.title}</dd></div>
              <div><dt>Сетка</dt><dd>${r.grid}</dd></div>
              <div><dt>Тейк-профит</dt><dd>${r.exit}</dd></div>
            </dl>
            <button type="button" data-open-catalog="${r.runId}">Карточка стратегии</button>
          </td>
        </tr>`;
    }).join('');
  }

  function setStrategyExpansion(id, expanded) {
    const button = find(`[data-strategy="${id}"]`);
    button.setAttribute('aria-expanded', String(expanded));
    button.closest('tr').classList.toggle('selected', expanded);
    find(`#sol-detail-${id}`).hidden = !expanded;
  }

  function drawCatalog() {
    const pageSize = Number(find('#sol-catalog-size').value);
    const criteria = Object.fromEntries(new FormData(filters));
    const query = criteria.query.trim().toLocaleLowerCase('ru');
    const filterFields = ['symbol', 'side', 'mode'];
    const matched = results.filter((r) => {
      const search = `${r.id} ${r.symbol} ${r.title} ${r.grid}`.toLocaleLowerCase('ru');
      const review = hasSavedVerification(r) ? 'checked' : 'unchecked';
      return search.includes(query) && (!criteria.verification || review === criteria.verification)
        && (!criteria.period || r.packageId === criteria.period)
        && filterFields.every((field) => !criteria[field] || r[field] === criteria[field]);
    }).sort((a, b) => resultSorters[criteria.sort](a, b) || resultSorters.id(a, b));
    const pageCount = Math.max(1, Math.ceil(matched.length / pageSize));
    catalogPage = Math.max(1, Math.min(catalogPage, pageCount));
    const start = (catalogPage - 1) * pageSize;
    const rows = matched.slice(start, start + pageSize);
    find('#sol-catalog-count').textContent = `Найдено: ${matched.length} из ${results.length}`;
    find('#sol-catalog-table').hidden = rows.length === 0;
    find('#sol-catalog-empty').hidden = rows.length > 0;
    find('#sol-catalog-pages').hidden = rows.length === 0;
    find('#sol-catalog-page').textContent = rows.length ? `${start + 1}–${start + rows.length} из ${matched.length} · страница ${catalogPage} из ${pageCount}` : 'Нет результатов';
    find('#sol-catalog-prev').disabled = catalogPage === 1;
    find('#sol-catalog-next').disabled = catalogPage === pageCount;
    drawCatalogPages(pageCount);
    find('#sol-catalog-rows').innerHTML = rows.map((r) => `
      <tr>
        <td><button type="button" data-catalog-strategy="${r.runId}" aria-label="${r.title} · ${r.id} · пакет ${r.packageId}">${r.title}</button><div class="quiet">${archiveRecordLabel(r) || r.id} · пакет ${r.packageId} · ${r.grid}</div><div class="quiet">${r.dates}</div></td>
        <td>${r.symbol} ${r.side}</td>
        <td>${hasSavedVerification(r) ? 'Выполнена' : 'Без сверки'}</td>
        <td class="${r.local.net < 0 ? 'loss' : ''}">${money(r.local.net)}</td>
        <td>${money(r.local.dd)}</td>
      </tr>`).join('');
  }

  function drawCatalogPages(pageCount) {
    const pages = [...new Set([1, catalogPage - 1, catalogPage, catalogPage + 1, pageCount])]
      .filter((page) => page >= 1 && page <= pageCount).sort((a, b) => a - b);
    find('#sol-catalog-page-links').innerHTML = pages.map((page, index) => {
      const gap = index > 0 && page - pages[index - 1] > 1 ? '<span aria-hidden="true">…</span>' : '';
      const current = page === catalogPage ? ' aria-current="page"' : '';
      return `${gap}<button type="button" class="button button-secondary" data-catalog-page="${page}" aria-label="Страница ${page}"${current}>${page}</button>`;
    }).join('');
  }

  const parameterNames = {
    id: 'ID настройки', rationale: 'Обоснование', name: 'Индикатор', tf: 'Интервал',
    groups: 'Группа', add_groups: 'Группа сигнального добора', stop_groups: 'Группа сигнального стопа',
    left: 'Левый аргумент', right: 'Правый аргумент', operator: 'Оператор', value: 'Значение',
    method: 'Метод расчёта', shift: 'Сдвиг', source: 'Источник данных', period: 'Период индикатора',
    fast: 'Быстрый период', slow: 'Медленный период', increment: 'Шаг ускорения',
    maximum: 'Максимум ускорения', start: 'Начальное ускорение', mode: 'Режим ордеров',
    offsets: 'Отступ в модели', weights: 'Вес в модели', add_tf: 'Интервал проверки добора',
    kind: 'Режим тейк-профита', pnl: 'Порог тейк-профита', stop: 'Обычный стоп-лосс',
    stop_tf: 'Интервал сигнального стопа', early_offset: 'Минимальный отступ сигнального стопа',
  };
  const parameterValues = {
    SIMPLE: 'Простой', CUSTOM: 'Свой', SIGNAL: 'Сигнал',
    fixed: 'Простой (фиксированный)', signal: 'Сигнал',
    lt: 'Меньше (<)', gt: 'Больше (>)', gte: 'Больше или равно (≥)', lte: 'Меньше или равно (≤)',
    cross_up: 'Пересекает вверх', cross_down: 'Пересекает вниз',
    closed: 'Закрытая свеча', CLOSE: 'Закрытие', OPEN: 'Открытие', LOW: 'Минимум', HIGH: 'Максимум', VOLUME: 'Объём',
  };
  const escaped = (value) => String(value).replace(/[&<>"']/g, (char) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[char]));

  function parameterLabel(path, config) {
    return path.slice(1).map((part, index) => {
      const previous = path[index];
      if (typeof part === 'number') {
        if (['offsets', 'weights'].includes(previous)) return `ордер ${part + 1}`;
        if (typeof previous === 'number') return `условие ${part + 1}`;
        return part + 1;
      }
      if (part === 'pnl') return config.kind === 'signal' ? 'Минимальный рост от средней цены' : 'Целевой рост от средней цены';
      return parameterNames[part] || part;
    }).join(' · ');
  }

  function formatParameter(path, value) {
    const field = path.at(-1);
    if (value === null) return 'Не задано';
    if (typeof value === 'boolean') return value ? 'Включено' : 'Выключено';
    if (typeof value === 'number') {
      if (field === 'stop') return percent(-value);
      if (['pnl', 'early_offset'].includes(field) || path.at(-2) === 'offsets') return percent(value);
      if (path.at(-2) === 'weights') return String(value);
      if (['tf', 'add_tf', 'stop_tf'].includes(field)) return `${value} мин`;
      return decimal.format(value);
    }
    return parameterValues[value] || value;
  }

  function parameterRows(section, config) {
    const rows = [];
    function walk(value, path) {
      if (value === undefined) return;
      if (Array.isArray(value) && value.length) {
        value.forEach((item, index) => walk(item, [...path, index]));
        return;
      }
      if (value && typeof value === 'object' && !Array.isArray(value) && Object.keys(value).length) {
        Object.entries(value).forEach(([key, item]) => walk(item, [...path, key]));
        return;
      }
      const label = parameterLabel(path, config);
      const local = Array.isArray(value) ? 'Нет' : formatParameter(path, value);
      rows.push([label, local]);
    }
    if (Object.keys(config).length) walk(config, [section]);
    return rows;
  }

  function exactFields(title, rows) {
    if (!rows.length) return '';
    return `<section>
      <h3>${escaped(title)}</h3>
      <table aria-label="${escaped(title)}"><thead><tr><th scope="col">Поле</th><th scope="col">Значение</th></tr></thead><tbody>
        ${rows.map(([field, value]) => `<tr><th scope="row">${escaped(field)}</th><td>${escaped(value)}</td></tr>`).join('')}
      </tbody></table>
    </section>`;
  }

  const signalOperators = { lt: '<', gt: '>', lte: '≤', gte: '≥', eq: '=', cross_up: 'пересекает вверх', cross_down: 'пересекает вниз' };
  const signalIndicators = {
    'Exponential Moving Average': 'EMA', 'MACD (Trend)': 'MACD Trend',
    'Relative Strength Index': 'RSI', 'Money Flow Index': 'MFI', 'Parabolic SAR': 'PSAR',
  };
  const signalPrices = { CLOSE: 'закрытие', OPEN: 'открытие', LOW: 'минимум', HIGH: 'максимум', VOLUME: 'объём' };

  function timeframe(minutes) {
    if (minutes % 1440 === 0) return `D${minutes / 1440}`;
    if (minutes % 60 === 0) return `H${minutes / 60}`;
    return `M${minutes}`;
  }

  function signalArgument(argument, showShift = true) {
    if (argument.name === 'Constant') return decimal.format(argument.value);
    const label = argument.name === 'Candle' ? signalPrices[argument.source] || argument.source
      : signalIndicators[argument.name] || argument.name;
    let parameters = '';
    if (argument.fast !== undefined) parameters = [argument.fast, argument.slow, argument.period].join('/');
    else if (argument.period !== undefined) parameters = argument.period;
    const shift = argument.shift || 0;
    const suffix = showShift ? ['', ' (пред. свеча)', ' (две свечи назад)'][shift] ?? ` (сдвиг ${shift})` : '';
    return `${timeframe(argument.tf)} ${label}${parameters ? `(${parameters})` : ''}${suffix}`;
  }

  function sameSignalSeries(left, right) {
    const { shift: leftShift, ...leftSeries } = left;
    const { shift: rightShift, ...rightSeries } = right;
    return left.name !== 'Constant' && left.method === 'closed'
      && sameSignalArgument(leftSeries, rightSeries);
  }

  function sameSignalArgument(left, right) {
    const keys = Object.keys(left);
    return keys.length === Object.keys(right).length && keys.every((key) => left[key] === right[key]);
  }

  function signalRules(group) {
    const rules = [];
    for (let index = 0; index < group.length; index += 1) {
      const { left, operator, right } = group[index];
      const next = group[index + 1];
      // Collapse exactly x[0] > x[1] > x[2] (or the decreasing sequence).
      if (next && ['lt', 'gt'].includes(operator) && next.operator === operator
        && (left.shift ?? 0) === 0 && right.shift === 1 && next.right.shift === 2
        && sameSignalSeries(left, right) && sameSignalArgument(right, next.left) && sameSignalSeries(left, next.right)) {
        rules.push(`${signalArgument(left, false)} ${operator === 'gt' ? 'растёт' : 'снижается'} два закрытия подряд`);
        index += 1;
      } else if (next && left.name === 'Candle' && left.source === 'VOLUME'
        && operator === 'gt' && next.operator === operator && (left.shift ?? 0) === 0
        && right.shift === 1 && next.right.shift === 2 && sameSignalArgument(left, next.left)
        && sameSignalSeries(left, right) && sameSignalSeries(left, next.right)) {
        rules.push(`${signalArgument(left)} выше объёма каждой из двух предыдущих свечей`);
        index += 1;
      } else {
        rules.push(`${signalArgument(left)} ${signalOperators[operator] || operator} ${signalArgument(right)}`);
      }
    }
    return rules;
  }

  function ruleGroups(groups) {
    return groups.map((group, index) => `<div class="rule-group">
      ${index ? '<p class="rule-or">ИЛИ</p>' : ''}
      <p class="${groups.length > 1 ? 'rule-choice' : 'quiet'}">${groups.length > 1 ? `Группа ${index + 1} · ` : ''}${group.length === 1 ? 'Одно условие' : 'Все условия одновременно'}</p>
      <ul>${signalRules(group).map((line) => `<li>${escaped(line)}</li>`).join('')}</ul>
    </div>`).join('');
  }

  const noRunData = 'Нет данных';
  const takeModes = { fixed: 'Фиксированный', signal: 'По сигналу', partial: 'Частичный' };

  function runStage(run, key, legacyGroups, legacyInterval) {
    const rules = run.strategy || {};
    const groups = rules[key + '_groups'] ?? legacyGroups;
    const schedules = rules.group_schedules?.[key];
    if (schedules?.length) {
      const labels = schedules.map(({ mode, intervals }) => mode === 'fixed_closes'
        ? `на закрытии ${intervals.map(timeframe).join(' / ')}`
        : 'на закрытиях свечей индикаторов группы');
      const timing = labels.every((label) => label === labels[0]) ? labels[0]
        : labels.map((label, index) => `группа ${index + 1} — ${label}`).join('; ');
      return { groups, timing };
    }
    const scheduleMode = key === 'entry' ? rules.evaluation_schedule
      : rules.evaluation_schedule && rules.evaluation_schedule !== 'per_group' ? 'union_closes' : undefined;
    const interval = scheduleMode === 'legacy_trigger_only' ? run.execution?.legacy_trigger_tf : legacyInterval;
    const timing = scheduleMode === 'union_closes' ? 'на закрытиях свечей индикаторов'
      : interval ? `на закрытии ${timeframe(interval)}` : noRunData;
    return { groups, timing };
  }

  function describeRun(strategy) {
    const run = strategy.local.run || {};
    const engine = run.engine || {};
    const legacy = strategy.config;
    // Optional engine defaults apply only to a saved simulator configuration. Required cost fields have no default.
    const knownConfig = run.schema_version === 1;
    const configured = (key, fallback) => Object.hasOwn(engine, key) ? engine[key] : fallback;
    const nextOpen = configured('next_open', knownConfig ? false : legacy.entry.next_open);
    const reference = nextOpen === true ? 'следующее открытие M1'
      : nextOpen === false ? 'закрытие сигнальной свечи' : noRunData;
    const firstOffset = configured('first_order_offset', knownConfig ? 0 : legacy.entry.first_order_offset);
    const firstType = Number.isFinite(firstOffset) ? firstOffset > 0 ? 'Лимитный' : 'Рыночный' : noRunData;
    const pullUp = configured('pull_up', knownConfig ? null : legacy.entry.pull_up);
    const pullUpText = Number.isFinite(pullUp) ? `${percent(pullUp)} в сторону позиции от опорной цены · действует до исполнения первого ордера`
      : pullUp === null ? 'Отключена' : noRunData;
    const entryOffset = Number.isFinite(firstOffset) ? adverseOffset(firstOffset, strategy.side) : noRunData;
    const entry = runStage(run, 'entry', legacy.entry.groups, legacy.entry.tf);
    const entryFacts = [['Тип первого ордера', firstType], ['Проверка входа', entry.timing]];
    if (firstType === 'Рыночный') entryFacts.push(['Исполнение', reference]);
    if (firstType === 'Лимитный') {
      entryFacts.push(['Опорная цена', reference], ['Отступ первого ордера', entryOffset], ['Подтяжка', pullUpText]);
    }
    const priority = configured('limit_entry_priority', knownConfig ? 'pull_up' : undefined);
    const sameBar = run.execution?.allow_entry_on_exit_bar ?? engine.allow_entry_on_exit_bar;

    const { groups: addGroups, timing: addTiming } = runStage(run, 'add', legacy.grid.add_groups, legacy.grid.add_tf);
    const grid = { ...legacy.grid, mode: configured('mode', legacy.grid.mode), offsets: configured('offsets', legacy.grid.offsets),
      weights: configured('weights', legacy.grid.weights), max_resting_limits: configured('max_resting_limits', knownConfig ? undefined : legacy.grid.max_resting_limits),
      add_groups: addGroups };
    const exitKind = configured('exit', legacy.exit.kind);
    const kind = !takeModes[exitKind] && exitKind !== 'reference' && legacy.exit.groups?.length ? 'signal' : exitKind;
    const pnl = configured('pnl', legacy.exit.pnl);
    const take = runStage(run, 'exit', legacy.exit.groups, legacy.exit.tf);
    const takeFacts = [['Режим тейк-профита', takeModes[kind] || noRunData]];
    const takeOrders = kind === 'partial' ? configured('take_profits', knownConfig ? undefined : legacy.exit.take_profits) : undefined;
    const levels = (takeOrders || []).map(({ offset, share }, index) =>
      [`Уровень ${index + 1}`, plannedMove(offset), numberPercent(share)]);
    if (kind === 'fixed') takeFacts.push(['Цель от средней цены в сторону позиции', plannedMove(pnl)]);
    if (kind === 'signal') {
      takeFacts.push(['Порог движения в сторону позиции от средней цены', pnl === null ? 'Отключён' : Number.isFinite(pnl) ? `≥ ${percent(pnl)}` : noRunData],
        ['Проверка сигнала тейка', take.timing], ['Исполнение по сигналу', reference]);
    }
    if (kind === 'partial') takeFacts.push(['База уровней', 'Средняя цена входа · движение в сторону позиции']);

    const stopAmount = configured('stop', legacy.exit.stop);
    const stopBasis = grid.mode === 'SIGNAL' ? 'last_fill_percent'
      : configured('stop_basis', knownConfig ? 'anchor_additive' : strategy.stopBasis);
    const stopClose = configured('stop_close', knownConfig ? false : legacy.exit.stop_close);
    const isLastFill = stopBasis === 'last_fill_percent';
    const isAnchor = stopBasis === 'anchor_additive';
    const ordinary = [];
    if (!Number.isFinite(stopAmount)) ordinary.push(['Обычный стоп', stopAmount === null ? 'Отключён' : noRunData]);
    else {
      const stopOffset = isAnchor ? stopAmount + grid.offsets.at(-1) : stopAmount;
      const basis = isLastFill ? 'цена последнего исполнения' : isAnchor ? 'цена первого ордера' : noRunData;
      ordinary.push(['Обычный стоп', isLastFill || isAnchor ? adverseOffset(stopOffset, strategy.side) : noRunData], ['База обычного стопа', basis]);
      if (isAnchor && grid.offsets.length > 1) ordinary.push(['Отступ обычного стопа', `${percent(grid.offsets.at(-1))} сетка + ${percent(stopAmount)} стоп`]);
      if (!isLastFill && !isAnchor) ordinary.push(['Настроенный отступ стопа', percent(stopAmount)]);
      ordinary.push(['Активация обычного стопа', grid.offsets.length > 1 ? 'После исполнения всей сетки' : 'После входа'],
        ['Срабатывание обычного стопа', stopClose === true ? 'На закрытии M1' : stopClose === false ? 'При касании уровня' : noRunData]);
    }
    const signal = runStage(run, 'stop', legacy.exit.stop_groups, legacy.exit.stop_tf);
    const signalStop = configured('signal_stop', knownConfig ? null
      : legacy.exit.stop_groups?.length ? { offset: legacy.exit.early_offset } : undefined);
    const signalFacts = [];
    if (signalStop) {
      const { offset } = signalStop;
      signalFacts.push(['Проверка сигнального стопа', signal.timing],
        ['Порог сигнального стопа от средней цены', offset === null ? 'Отключён'
          : Number.isFinite(offset) ? `${offset < 0 ? '≤' : '≥'} ${percent(offset)}` : noRunData],
        ['Исполнение сигнального стопа', reference]);
    } else if (!knownConfig && signalStop === undefined) {
      signalFacts.push(['Сигнальный стоп', noRunData]);
    }
    const breakEven = configured('break_even', knownConfig ? null : legacy.exit.break_even);
    const protection = [];
    if (breakEven && kind === 'partial') {
      const basis = breakEven.basis === 'take_profit' ? 'Сначала средняя цена входа, затем цена предыдущего тейка'
        : breakEven.basis === 'average' ? 'Средняя цена входа' : noRunData;
      protection.push(['Активация безубытка', 'После первого частичного тейка · оставшиеся доборы отменяются'],
        ['База безубытка', basis], ['Смещение безубытка в сторону позиции', plannedMove(breakEven.offset)]);
    }
    return { run, entry, entryFacts, firstType, entryOffset, priority, sameBar,
      grid, addTiming, kind, take, takeFacts, levels, ordinary, signal, signalStop, signalFacts, protection };
  }

  const numberPercent = (amount) => Number.isFinite(amount) ? percent(amount) : noRunData;
  const plannedMove = (amount) => Number.isFinite(amount) && amount > 0 ? `+${percent(amount)}` : numberPercent(amount);
  const adverseOffset = (amount, side) => amount ? `${side === 'SHORT' ? '+' : '−'}${percent(amount)}` : percent(amount);

  function runFacts(rows) {
    return rows.map(([label, value]) => `<p><span class="quiet">${escaped(label)}</span> · ${escaped(value)}</p>`).join('');
  }

  function showRunGroups(groups) {
    return groups?.length ? ruleGroups(groups) : `<p class="quiet">Условия сигнала · ${noRunData}</p>`;
  }

  function gridSummary(model, side) {
    const { grid, firstType, entryOffset, addTiming } = model;
    const totalWeight = grid.weights.reduce((total, weight) => total + weight, 0);
    const shareFormat = new Intl.NumberFormat('ru-RU', { style: 'percent', maximumFractionDigits: 2 });
    const signal = grid.mode === 'SIGNAL';
    const hasAdds = grid.offsets.length > 1;
    return `
      ${hasAdds ? `<p class="quiet">Отступ добора от первого входа${signal ? ' · для добора нужны и отступ, и сигнал' : ''}</p>` : '<p class="quiet">Вся доля в первом ордере.</p>'}
      <table class="grid-orders" aria-label="Ордеры сетки">
        <thead><tr><th scope="col">Ордер</th><th scope="col">Отступ</th><th scope="col">Доля</th><th scope="col">Тип</th></tr></thead>
        <tbody>${grid.offsets.map((offset, index) => `<tr>
          <th scope="row">${index ? `Добор ${index}` : 'Первый'}</th><td>${index ? adverseOffset(offset, side) : entryOffset}</td>
          <td>${shareFormat.format(grid.weights[index] / totalWeight)}</td><td>${index ? signal ? 'По сигналу' : 'Лимитный' : firstType}</td>
        </tr>`).join('')}</tbody>
      </table>
      ${grid.max_resting_limits ? `<p class="quiet">Активных лимитных ордеров одновременно · ${grid.max_resting_limits}</p>` : ''}
      ${hasAdds && signal ? `<div class="rule-signal">
        <p class="rule-key">Сигнал добора · ${escaped(addTiming)}</p>
        ${showRunGroups(grid.add_groups)}
      </div>` : ''}`;
  }

  function takeLevels(levels) {
    if (!levels.length) return `<p class="quiet">Уровни · ${noRunData}</p>`;
    return `<table class="grid-orders" aria-label="Уровни частичного тейк-профита">
      <thead><tr><th scope="col">Уровень</th><th scope="col">Отступ</th><th scope="col">Доля закрытия</th></tr></thead>
      <tbody>${levels.map(([label, offset, share]) => `
        <tr><th scope="row">${label}</th><td>${offset}</td><td>${share}</td></tr>`).join('')}</tbody>
    </table>
    <p class="quiet">Последний уровень закрывает остаток с учётом округления.</p>`;
  }

  function strategyParameters(strategy, model, exactOpen) {
    const { entry, entryFacts, firstType, grid, addTiming, priority, sameBar, kind, take, takeFacts,
      levels, ordinary, signal, signalStop, signalFacts, protection } = model;
    const { entry: legacyEntry, exit: legacyExit } = strategy.config;
    const entryDetails = [
      ...entryFacts,
      ...(firstType === 'Лимитный' ? [['Приоритет при касании обоих уровней', priority === 'fill' ? 'Исполнение'
        : priority === 'pull_up' ? 'Подтяжка' : noRunData]] : []),
      ['Повторный вход на свече выхода', typeof sameBar === 'boolean' ? sameBar ? 'Разрешён' : 'Запрещён' : noRunData],
      ...parameterRows('entry', { id: legacyEntry.id, rationale: legacyEntry.rationale, groups: entry.groups }),
    ];
    const { add_tf, ...gridDetails } = grid;
    const exact = [
      ['Вход', entryDetails],
      ['Сетка и доборы', [
        ...(grid.mode === 'SIGNAL' ? [['Проверка сигнала добора', addTiming]] : []),
        ...parameterRows('grid', gridDetails),
      ]],
      ['Тейк-профит', [
        ...takeFacts,
        ...levels.flatMap(([label, offset, share]) => [[`${label} · Отступ`, offset], [`${label} · Доля закрытия`, share]]),
        ...parameterRows('exit', { id: legacyExit.id, rationale: legacyExit.rationale,
          groups: kind === 'signal' ? take.groups : undefined }),
      ]],
      ['Стоп-лосс', [
        ...ordinary, ...signalFacts, ...protection,
        ...parameterRows('exit', { stop_groups: signalStop ? signal.groups : undefined }),
      ]],
    ].map(([title, rows]) => exactFields(title, rows)).join('');
    return `<div class="strategy-rules">
      <div class="strategy-rule-column">
        <section class="panel strategy-rule" aria-labelledby="sol-rule-entry">
          <div class="strategy-rule-heading"><h3 id="sol-rule-entry">Вход</h3><span class="quiet">${escaped(entry.timing)}</span></div>
          ${showRunGroups(entry.groups)}
          ${runFacts(entryFacts.filter(([label]) => label !== 'Проверка входа'))}
        </section>
        <section class="panel strategy-rule" aria-labelledby="sol-rule-grid">
          <div class="strategy-rule-heading"><h3 id="sol-rule-grid">Сетка и доборы</h3><span class="quiet">${escaped(parameterValues[grid.mode] || grid.mode)} · ${grid.offsets.length} орд.</span></div>
          ${gridSummary(model, strategy.side)}
        </section>
      </div>
      <div class="strategy-rule-column">
        <section class="panel strategy-rule" aria-labelledby="sol-rule-take">
          <div class="strategy-rule-heading"><h3 id="sol-rule-take">Тейк-профит</h3><span class="quiet">${takeModes[kind] || noRunData}</span></div>
          ${runFacts(takeFacts.slice(1))}
          ${kind === 'signal' ? showRunGroups(take.groups) : ''}
          ${kind === 'partial' ? takeLevels(levels) : ''}
        </section>
        <section class="panel strategy-rule" aria-labelledby="sol-rule-stop">
          <div class="strategy-rule-heading"><h3 id="sol-rule-stop">Стоп-лосс</h3></div>
          ${runFacts(ordinary)}
          ${signalFacts.length ? `<div class="rule-signal">
            ${signalStop ? '<p class="rule-key">Сигнальный стоп</p>' : ''}
            ${runFacts(signalFacts)}
            ${signalStop ? showRunGroups(signal.groups) : ''}
          </div>` : ''}
          ${protection.length ? `<div class="rule-signal"><p class="rule-key">Безубыток</p>${runFacts(protection)}</div>` : ''}
        </section>
      </div>
    </div>
    <details class="disclosure parameter-group" id="sol-exact-parameters"${exactOpen ? ' open' : ''}>
      <summary>Точные настройки</summary>
      ${exact}
    </details>`;
  }

  function calculationConditions(run) {
    const { engine = {}, conditions = {} } = run;
    const { pnl = {} } = conditions;
    const serviceFee = run.service_fee_model;
    const fee = (value) => Number.isFinite(value) ? `${feeDecimals.format(value * 100)}%` : noRunData;
    const feeText = Number.isFinite(engine.maker_fee) || Number.isFinite(engine.taker_fee)
      ? `Maker ${fee(engine.maker_fee)} · Taker ${fee(engine.taker_fee)}` : noRunData;
    const inclusion = (value) => value === true ? 'Учтено' : value === false ? 'Исключено' : noRunData;
    const calculated = (value) => value === true ? 'Рассчитывался' : value === false ? 'Не рассчитывался' : noRunData;
    const serviceText = serviceFee === null ? 'Не рассчитывался'
      : serviceFee ? `${numberPercent(serviceFee.positive_gross_share)} от положительного ценового P&L · лимит ${Number.isFinite(serviceFee.monthly_cap_usdt) ? `${decimal.format(serviceFee.monthly_cap_usdt)} USDT/мес.` : noRunData}`
      : noRunData;
    const blocks = conditions.additional_risk_blocks;
    const rows = [
      ['Профиль', conditions.profile || noRunData],
      ['Биржевые комиссии', feeText],
      ['Проскальзывание', engine.slippage === 0 ? '0% · отключено' : numberPercent(engine.slippage)],
      ['Расчёт фандинга', calculated(conditions.funding_calculated)],
      ['Расчёт сбора Veles', serviceText],
      ['Дополнительные блокировки', blocks === true ? 'Включены' : blocks === false ? 'Отключены' : noRunData],
      ['Биржевые комиссии в P&L', inclusion(pnl.exchange_fees)],
      ['Фандинг в P&L', inclusion(pnl.funding)],
      ['Сбор Veles в P&L', inclusion(pnl.veles_fee)],
    ];
    return rows.map(([label, value]) => `<div><dt>${escaped(label)}</dt><dd>${escaped(value)}</dd></div>`).join('');
  }

  function matchingVelesCheck(strategy) {
    const checked = velesChecks.get(strategy.runId);
    if (!checked) return undefined;
    const pkg = packages.get(strategy.packageId);
    const { period, engine, strategy: replayRules } = checked.replay;
    const { entry, grid, exit } = strategy.config;
    const samePeriod = period.start_ms === Date.parse(`${pkg.start}+03:00`) && period.end_ms === Date.parse(`${pkg.end}+03:00`);
    const market = checked.market || snapshot.comparison;
    const sameMarket = market.pair === strategy.symbol && market.side === strategy.side;
    const schedule = strategy.local.run?.strategy?.evaluation_schedule || 'per_group';
    const sameSchedule = replayRules.evaluation_schedule === schedule;
    const sameValues = (actual, saved) => JSON.stringify(actual) === JSON.stringify(saved);
    const sameFilters = (stage, groups = [], interval) => sameValues(replayRules[`${stage}_groups`] || [], groups)
      && (schedule === 'union_closes'
        || sameValues(replayRules.group_schedules?.[stage] || [], groups.map(() => ({ mode: 'fixed_closes', intervals: [interval] }))));
    const sameConfig = engine.mode === grid.mode && engine.exit === exit.kind && engine.pnl === exit.pnl && engine.stop === exit.stop
      && sameValues(engine.offsets, grid.offsets) && sameValues(engine.weights, grid.weights)
      && sameFilters('entry', entry.groups, entry.tf) && sameFilters('add', grid.add_groups, grid.add_tf)
      && (exit.kind === 'fixed' || sameFilters('exit', exit.groups, exit.tf))
      && sameFilters('stop', exit.stop_groups, exit.stop_tf) && engine.signal_stop?.offset === exit.early_offset;
    return samePeriod && sameMarket && sameSchedule && sameConfig ? checked : undefined;
  }

  function hasSavedVerification(strategy) {
    return verification.get(strategy.runId) === 'checked' && Boolean(matchingVelesCheck(strategy));
  }

  const hasDeposit = (deposit) => Number.isFinite(deposit) && deposit > 0;
  const depositLabel = (deposit) => hasDeposit(deposit) ? `депозит ${decimal.format(deposit)} USDT` : 'Депозит не указан';

  const indicatorStages = { entry: 'Вход', add: 'Добор', exit: 'Тейк', stop: 'Стоп' };
  const indicatorSources = { veles_chart: 'График Veles', server_backtest: 'Серверный бэктест' };
  const indicatorDate = new Intl.DateTimeFormat('ru-RU', {
    timeZone: 'Europe/Moscow', year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', second: '2-digit',
  });

  function evidenceTime(value) {
    return typeof value === 'string' && /(?:Z|[+-]\d\d:\d\d)$/.test(value) ? Date.parse(value) : NaN;
  }

  function reviewIndicator(check) {
    if (!check) return null;
    const { indicator, stage, evidence, values = {}, signalTimes = {} } = check;
    const source = indicatorSources[evidence?.source];
    if (!indicator?.name || !Number.isInteger(indicator.tf) || indicator.tf <= 0 || !indicatorStages[stage] || !source) return null;

    const localCandle = evidenceTime(values.local?.candleAt);
    const velesCandle = evidenceTime(values.veles?.candleAt);
    const localValue = values.local?.value;
    const velesValue = values.veles?.value;
    const comparableValues = Boolean(check.unit) && Number.isFinite(localValue) && Number.isFinite(velesValue)
      && Number.isFinite(localCandle) && localCandle === velesCandle;
    const localSignal = evidenceTime(signalTimes.local);
    const velesSignal = evidenceTime(signalTimes.veles);
    const verifiedSignalTimes = evidence.source === 'server_backtest' ? evidence.isolatedFilter === true
      : comparableValues && evidence.signalTimesConfirmed === true;
    const comparableSignals = verifiedSignalTimes && Number.isFinite(localSignal) && Number.isFinite(velesSignal);
    if (!comparableValues && !comparableSignals) return null;

    const valueDifference = comparableValues ? Math.abs(localValue - velesValue) : null;
    const timingDiffers = comparableSignals && localSignal !== velesSignal;
    const first = Math.min(valueDifference > 0 ? localCandle : Infinity,
      timingDiffers ? Math.min(localSignal, velesSignal) : Infinity);
    return { check, source, first, valueDifference, timingDiffers, comparableValues };
  }

  function indicatorTimeMarkup(value) {
    const timestamp = new Date(value);
    return `<time datetime="${timestamp.toISOString()}">${indicatorDate.format(timestamp)} МСК (UTC+3)</time>`;
  }

  function renderIndicatorDifferences(rows, isDemo) {
    if (!rows.length) return '';
    return `<section class="indicator-differences" aria-labelledby="sol-indicator-title">
      <h4 id="sol-indicator-title">Расхождения по индикаторам</h4>
      <div class="table-scroll" role="region" aria-labelledby="sol-indicator-title" tabindex="0">
        <table class="indicator-metrics">
          <thead><tr><th scope="col">Индикатор</th><th scope="col">Первое расхождение</th>
            <th scope="col">Локально</th><th scope="col">Veles</th><th scope="col">Абс. разница</th></tr></thead>
          <tbody>${rows.map(({ check, source, first, valueDifference, timingDiffers, comparableValues }) => {
            const { indicator, stage, unit, values, signalTimes } = check;
            const settings = [timeframe(indicator.tf), Number.isFinite(indicator.period) ? `период ${decimal.format(indicator.period)}` : '',
              indicator.settings].filter(Boolean).join(' · ');
            const valueLabel = (value) => Number.isFinite(value) ? `${decimal.format(value)}${unit ? ` ${escaped(unit)}` : ''}` : '';
            const side = (key) => {
              const value = comparableValues || (key === 'local' && unit) ? valueLabel(values?.[key]?.value) : '';
              const signal = timingDiffers ? `<span class="indicator-note">Сигнал ${indicatorTimeMarkup(signalTimes[key])}</span>` : '';
              return `<td>${value}${signal}</td>`;
            };
            return `<tr>
              <th scope="row">${escaped(indicator.name)}<span class="indicator-note">${escaped(settings)}</span>
                <span class="indicator-note">${indicatorStages[stage]}</span></th>
              <td>${indicatorTimeMarkup(first)}<span class="indicator-note">${source}${isDemo ? ' · демо' : ''}</span></td>
              ${side('local')}${side('veles')}<td>${valueLabel(valueDifference)}</td>
            </tr>`;
          }).join('')}</tbody>
        </table>
      </div>
    </section>`;
  }

  function verificationReport(strategy, checked) {
    if (!checked) return '';
    const journalNetHint = {
      rounded_deal_journal_sum: 'Сумма строк журнала, округлённых до цента',
      truncated_deal_journal_sum: 'Сумма строк журнала, усечённых до цента',
    }[strategy.local.run?.conditions?.pnl?.metric];
    const metrics = [
      ['Число сделок', strategy.local.trades, checked.trades],
      ['Чистый P&L закрытых сделок, USDT', money(strategy.local.net), money(checked.net),
        journalNetHint],
      ['Просадка по округлённому журналу закрытых сделок, USDT', money(strategy.local.dd), money(checked.dd)],
    ];
    const headerNet = checked.header_net;
    if (Number.isFinite(headerNet?.local_usdt) && Number.isFinite(headerNet.veles_usdt)) {
      metrics.splice(2, 0, ['Итоговый Net по правилам Veles', `${money(headerNet.local_usdt)} USDT`, `${money(headerNet.veles_usdt)} USDT`,
        'Учитывает уже уплаченную биржевую комиссию по сделке, открытой на конец бэктеста']);
    }
    const minuteMpu = checked.minute_close_mpu;
    if (Number.isFinite(minuteMpu?.local_usdt) && Number.isFinite(minuteMpu.veles_usdt)) {
      metrics.push(['МПУ по закрытиям минутных свечей', `${money(minuteMpu.local_usdt)} USDT`,
        `${money(minuteMpu.veles_usdt)} USDT`,
        'Максимальный плавающий убыток по закрытиям минутных свечей, включая минуту срабатывания стопа',
        minuteMpu.delta_usdt]);
    }
    const localDeposit = strategy.local.run?.engine?.deposit_usdt;
    const velesDeposit = checked.deposit_usdt;
    let verdict = '';
    if (hasDeposit(localDeposit) && hasDeposit(velesDeposit)) {
      if (localDeposit !== velesDeposit) {
        verdict = '<p class="quiet">Стратегия совпадает. Прогоны рассчитаны с разными депозитами</p>';
      } else {
        const sameTotals = metrics.every(([, local, veles]) => local === veles);
        verdict = `<p class="${sameTotals ? 'field-match' : 'field-difference'}">${sameTotals ? 'Показанные метрики совпали' : 'Есть расхождения в метриках'}</p>`;
      }
    }
    const reviewedIndicators = (checked.indicatorChecks || []).map(reviewIndicator);
    const indicatorDifferences = reviewedIndicators.filter((row) => row && Number.isFinite(row.first))
      .sort((a, b) => a.first - b.first);
    const checkedCount = reviewedIndicators.filter(Boolean).length;
    const indicatorStatus = !checkedCount ? 'Индикаторы не проверены'
      : checkedCount < reviewedIndicators.length ? 'Часть индикаторов не проверена' : '';
    return `
      <article class="panel history-check" id="sol-veles-report" aria-labelledby="sol-veles-title">
        <h3 id="sol-veles-title" tabindex="-1">Сверка с Veles</h3>
        ${verdict}
        ${strategy.demo ? '<p class="quiet">Демонстрационные данные</p>' : ''}
        ${indicatorStatus ? `<p class="quiet" id="sol-indicator-status">${indicatorStatus}</p>` : ''}
        <div class="table-scroll" role="region" aria-label="Сравнение результатов локального бэктеста и Veles">
          <table class="history-metrics">
            <thead><tr>
              <th scope="col">Метрика</th>
              <th scope="col">Локальный бэктест <span class="quiet history-deposit">${depositLabel(localDeposit)}</span></th>
              <th scope="col">Veles <span class="quiet history-deposit">${depositLabel(velesDeposit)}</span></th>
            </tr></thead>
            <tbody>${metrics.map(([label, local, veles, hint, delta]) => `
              <tr><th scope="row">${escaped(label)}
                ${hint ? `<span class="quiet history-metric-hint">${escaped(hint)}</span>` : ''}
                ${Number.isFinite(delta) && delta !== 0
                  ? `<span class="field-difference history-metric-hint">Расхождение ${money(Math.abs(delta))} USDT</span>` : ''}</th>
                <td>${local}</td><td>${veles}</td></tr>`).join('')}
            </tbody>
          </table>
        </div>
        ${checked.matched_closed_deals ? `<p class="quiet">По всем ${checked.matched_closed_deals} закрытым сделкам совпали время входа и выхода, причина выхода, число исполненных ордеров сетки и чистый P&amp;L до цента.</p>` : ''}
        ${checked.open_deals_at_end?.local === 1 && checked.open_deals_at_end.veles === 1
          ? '<p class="quiet">На конец периода в обоих прогонах осталось по одной открытой сделке.</p>' : ''}
        ${renderIndicatorDifferences(indicatorDifferences, strategy.demo)}
      </article>`;
  }

  function drawStrategyCard(strategy, { conditionsOpen = false, exactOpen = false } = {}) {
    const state = verification.get(strategy.runId);
    const checked = state === 'checked' ? matchingVelesCheck(strategy) : undefined;
    const { local } = strategy;
    const model = describeRun(strategy);
    find('#sol-catalog-detail').innerHTML = `
      <div class="strategy-history">
        <article class="panel history-check backtest-summary${checked ? '' : ' with-action'}" aria-labelledby="sol-local-title">
          <div class="backtest-heading">
            <h3 id="sol-local-title">Локальный бэктест</h3>
            <p class="quiet">${strategy.dates}</p>
          </div>
          ${checked ? '' : `<div class="backtest-action">
            <button class="button button-secondary" type="button" data-verify-veles="${strategy.runId}">Сверить с Veles</button>
            ${state === 'missing' ? '<p class="field-difference" id="sol-veles-status" tabindex="-1" role="status">Для этого прогона в архиве нет результата Veles с таким периодом и настройками. <span class="indicator-note">Индикаторы не проверены</span></p>' : ''}
          </div>`}
          <dl class="detail-fields backtest-metrics">
            <div><dt>Закрытый P&amp;L</dt><dd class="backtest-pnl${local.net < 0 ? ' loss' : ''}">${money(local.net)} USDT</dd></div>
            <div><dt>Просадка по закрытым сделкам</dt><dd>${money(local.dd)} USDT</dd></div>
            <div><dt>Сделки</dt><dd>${local.trades}</dd></div>
          </dl>
          <details class="disclosure backtest-conditions" id="sol-conditions"${conditionsOpen ? ' open' : ''}>
            <summary>Условия расчёта</summary>
            <dl class="detail-fields backtest-assumptions">
              ${calculationConditions(model.run)}
            </dl>
          </details>
        </article>
        ${verificationReport(strategy, checked)}
      </div>
      <section class="catalog-strategy-profile" aria-labelledby="sol-parameters-title">
        <h2 id="sol-parameters-title">Параметры стратегии</h2>
        ${strategyParameters(strategy, model, exactOpen)}
      </section>`;
  }

  function showCatalogList({ restoreFocus = false } = {}) {
    catalogTitle.textContent = 'Каталог стратегий';
    catalogMeta.hidden = true;
    catalogBack.hidden = true;
    find('#sol-catalog-list').hidden = false;
    find('#sol-catalog-strategy').hidden = true;
    if (restoreFocus) {
      const previous = lastCatalogStrategy && find(`[data-catalog-strategy="${lastCatalogStrategy}"]`);
      (previous || filters.elements.query).focus();
    }
  }

  function openStrategy(id) {
    const strategy = strategies.get(id);
    if (!strategy) return;
    lastCatalogStrategy = id;
    catalogTitle.textContent = strategy.title;
    catalogMeta.textContent = `${strategy.symbol} ${strategy.side} · Bybit USDT-M · ${archiveRecordLabel(strategy) || strategy.id} · Пакет ${strategy.packageId}`;
    catalogMeta.hidden = false;
    catalogBack.hidden = false;
    drawStrategyCard(strategy);
    find('#sol-catalog-list').hidden = true;
    find('#sol-catalog-strategy').hidden = false;
    catalog.scrollTop = 0;
    catalogTitle.focus();
  }

  function openCatalog(id) {
    filters.reset();
    const period = filters.elements.period;
    period.replaceChildren(new Option('Все периоды', ''), ...snapshot.packages.map((item) => new Option(periodLabel(item), item.id)));
    catalogPage = 1;
    lastCatalogStrategy = null;
    showCatalogList();
    drawCatalog();
    catalog.showModal();
    catalog.scrollTop = 0;
    if (id) openStrategy(id);
    else filters.elements.query.focus();
  }

  promptToggle.addEventListener('click', () => {
    const expanded = promptText.hidden;
    promptText.hidden = !expanded;
    promptToggle.setAttribute('aria-expanded', String(expanded));
  });
  form.addEventListener('input', updatePrompt);
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    find('#sol-progress-title').focus({ preventScroll: true });
    find('#sol-progress').scrollIntoView({ block: 'start' });
    if (demo?.active) return;
    demo = makeDemo(getValues());
    selectPackage(demo.packageId);
    showProgress();
    timer = window.setInterval(() => {
      demo.tick += 1;
      showProgress();
      if (!demo.active) window.clearInterval(timer);
    }, 950);
  });
  find('#sol-package-select').addEventListener('change', (event) => selectPackage(event.target.value));
  archiveRanges.forEach((range) => {
    const { metric, sort, trigger, popover, min, clear } = range;
    sort.addEventListener('click', () => {
      archiveSort = { metric, direction: nextArchiveDirection(range) };
      drawResults();
    });
    popover.addEventListener('input', drawResults);
    popover.addEventListener('toggle', ({ newState }) => {
      const opened = newState === 'open';
      trigger.setAttribute('aria-expanded', String(opened));
      if (opened) {
        openArchiveRange = range;
        positionArchiveFilter();
        if (popover.hasAttribute('data-positioned')) min.focus({ preventScroll: true });
      } else {
        if (openArchiveRange === range) openArchiveRange = null;
        popover.removeAttribute('data-positioned');
      }
    });
    clear.addEventListener('click', () => {
      clearArchiveRange(range);
      drawResults();
      min.focus();
    });
  });
  window.addEventListener('resize', positionArchiveFilter);
  window.addEventListener('scroll', positionArchiveFilter, { capture: true, passive: true });
  window.visualViewport?.addEventListener('resize', positionArchiveFilter);
  window.visualViewport?.addEventListener('scroll', positionArchiveFilter);
  find('#sol-archive-reset').addEventListener('click', () => {
    archiveRanges.forEach(clearArchiveRange);
    drawResults();
    find(`[data-archive-sort="${archiveSort.metric}"]`).focus({ preventScroll: true });
  });
  filters.addEventListener('submit', (event) => event.preventDefault());
  filters.addEventListener('input', () => {
    catalogPage = 1;
    drawCatalog();
  });
  find('#sol-catalog-size').addEventListener('change', () => {
    catalogPage = 1;
    drawCatalog();
  });
  find('#sol-catalog-reset').addEventListener('click', () => {
    filters.reset();
    catalogPage = 1;
    drawCatalog();
  });
  catalogBack.addEventListener('click', () => {
    drawCatalog();
    showCatalogList({ restoreFocus: true });
  });
  find('#sol-catalog-prev').addEventListener('click', () => {
    catalogPage -= 1;
    drawCatalog();
  });
  find('#sol-catalog-next').addEventListener('click', () => {
    catalogPage += 1;
    drawCatalog();
  });
  root.addEventListener('click', (event) => {
    const verify = event.target.closest('[data-verify-veles]');
    if (verify) {
      const strategy = strategies.get(verify.dataset.verifyVeles);
      if (!strategy) return;
      const state = matchingVelesCheck(strategy) ? 'checked' : 'missing';
      verification.set(strategy.runId, state);
      saveBrowserState();
      drawArchiveSummary();
      drawStrategyCard(strategy, {
        conditionsOpen: find('#sol-conditions')?.open,
        exactOpen: find('#sol-exact-parameters')?.open,
      });
      find(state === 'checked' ? '#sol-veles-title' : '#sol-veles-status').focus();
      return;
    }
    const pageButton = event.target.closest('[data-catalog-page]');
    if (pageButton) {
      catalogPage = Number(pageButton.dataset.catalogPage);
      drawCatalog();
      find(`[data-catalog-page="${catalogPage}"]`).focus();
      return;
    }
    const opener = event.target.closest('[data-open-catalog]');
    if (opener) {
      openCatalog(opener.dataset.openCatalog);
      return;
    }
    const catalogStrategy = event.target.closest('[data-catalog-strategy]');
    if (catalogStrategy) {
      openStrategy(catalogStrategy.dataset.catalogStrategy);
      return;
    }
    const strategy = event.target.closest('[data-strategy]');
    if (!strategy) return;
    const id = strategy.dataset.strategy;
    if (expandedStrategy) setStrategyExpansion(expandedStrategy, false);
    expandedStrategy = id === expandedStrategy ? null : id;
    if (expandedStrategy) setStrategyExpansion(expandedStrategy, true);
  });

  updatePrompt();
  showSelectedPackage();
})();
