(() => {
  const root = document.getElementById('sol-research-ui');
  const find = (selector) => root.querySelector(selector);
  const form = find('#sol-setup');
  const catalog = find('#sol-catalog');
  const filters = find('#sol-catalog-filters');
  const catalogTitle = find('#sol-catalog-title');
  const catalogMeta = find('#sol-catalog-meta');
  const catalogBack = find('#sol-catalog-back');
  const researchSettings = { totalAgents: 4, maxConcurrentAgents: 3 };
  const archiveRanges = [
    ['trades', 'Сделки', 'descending'], ['net', 'Чистая прибыль', 'descending'], ['mpu', 'МПУ, %', 'ascending'],
  ].map(([metric, label, defaultDirection]) => ({
    metric, label, defaultDirection, sort: find(`[data-archive-sort="${metric}"]`),
    min: find(`#sol-archive-${metric}-min`), max: find(`#sol-archive-${metric}-max`),
    trigger: find(`#sol-archive-${metric}-trigger`), popover: find(`#sol-archive-${metric}-filter`),
    clear: find(`#sol-archive-${metric}-clear`),
  }));
  let archiveSort = { metric: 'mpu', direction: 'ascending' };
  let openArchiveRange = null;
  const shortDate = (value) => value ? value.slice(0, 10).split('-').reverse().join('.') + ' ' + value.slice(11, 16) : '—';
  const snapshot = createDemo();
  const storageKey = 'crypto-trading-agent:landing-demo:v2';
  const packages = new Map(snapshot.map((item) => [item.id, item]));
  const stored = readBrowserState();
  for (const item of Array.isArray(stored.packages) ? stored.packages : []) {
    if (!item || !/^\d{3,12}$/.test(item.id) || packages.has(item.id) ||
        !/^[A-Z0-9]{3,20}$/.test(item.symbol) || !['LONG','SHORT'].includes(item.side) ||
        ![item.start, item.end].every(value => /^\d{4}-\d\d-\d\dT\d\d:\d\d$/.test(value)) ||
        !['deposit','capital','reinvest','gain','loss','sensitivity','leverage'].every(key =>
          Number.isFinite(Number(item[key])))) continue;
    packages.set(item.id, { ...item, status: item.status === 'running' ? 'interrupted' : item.status });
  }
  let selectedPackageId = packages.has(stored.selectedPackageId) ? stored.selectedPackageId : snapshot[0].id;
  const verification = new Set(Array.isArray(stored.verification) ? stored.verification : ['701-101-1:local']);
  const decimal = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 12 });
  const percent = (value) => `${value < 0 ? '−' : ''}${decimal.format(Math.abs(value) * 100)}%`;
  const results = [];
  const strategies = new Map();
  function addResults(pkg) {
    for (const strategy of demoCandidates(pkg)) {
      const { grid, exit } = strategy.config;
      const row = {
        ...strategy, runId: `${pkg.id}-${strategy.id}`, symbol: pkg.symbol, side: pkg.side, dates: periodLabel(pkg),
        grid: `${strategy.mode} · ордеров: ${grid.offsets.length}`,
        exit: `Фиксированный тейк ${percent(exit.pnl)}`,
      };
      results.push(row);
      strategies.set(row.runId, row);
    }
  }
  for (const pkg of packages.values()) {
    if (pkg.status === 'ready') addResults(pkg);
  }
  const number = new Intl.NumberFormat('ru-RU', { minimumFractionDigits:2, maximumFractionDigits:2 });
  const money = (value) => (value < 0 ? '−' : '') + number.format(Math.abs(value));
  const resultSorters = {
    id: (a, b) => a.id.localeCompare(b.id),
    net: (a, b) => b.local.net - a.local.net,
    mpu: (a, b) => a.local.mpu - b.local.mpu,
  };
  let catalogPage = 1;
  let lastCatalogStrategy = null;
  let expandedStrategy = null;
  let current = null, pending = false, synchronized = false;
  function readBrowserState() {
    try { return JSON.parse(localStorage.getItem(storageKey)) || {}; }
    catch { return {}; }
  }

  function saveBrowserState() {
    try {
      localStorage.setItem(storageKey, JSON.stringify({
        selectedPackageId, verification: [...verification],
        packages: [...packages.values()].filter((item) => !snapshot.includes(item)),
      }));
    } catch { /* Открытая страница остаётся доступной при недоступном хранилище браузера. */ }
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

  function packageDates({ start, end }) {
    const from = shortDate(start).slice(0, 10);
    const to = shortDate(end).slice(0, 10);
    return (from.slice(6) === to.slice(6) ? from.slice(0, 5) : from) + '–' + to;
  }

  function showSelectedPackage() {
    const pkg = packages.get(selectedPackageId);
    const selector = find('#sol-package-select');
    selector.replaceChildren(...[...packages.values()].map((item) => new Option(
      `${item.id} · ${item.symbol} ${item.side} · ${packageDates(item)}`, item.id, false, item.id === selectedPackageId,
    )));
    find('#package-value').textContent = selector.selectedOptions[0].textContent;
    find('#sol-metrics').hidden = pkg.status !== 'ready';
    const status = find('#sol-package-status');
    status.hidden = pkg.status === 'ready';
    status.textContent = ({
      running: 'Демо выполняется. Результат пока недоступен.',
      failed: 'Ошибка агента. Отчёт не сформирован, результат недоступен.',
      interrupted: 'Демо прервано. Отчёта нет, результат недоступен.',
    })[pkg.status] || '';
    find('#sol-package-results').hidden = pkg.status !== 'ready';
    drawArchiveSummary();
    drawResults();
  }

  function selectPackage(id) {
    if (!packages.has(id)) return;
    selectedPackageId = id;
    archiveSort = { metric: 'mpu', direction: 'ascending' };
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

  function updateSummary() {
    const p = getValues();
    form.elements.capital.setCustomValidity(Number(p.capital) < Number(p.deposit) ? 'Капитал должен покрывать депозит бота.' : '');
    form.elements.end.setCustomValidity(p.start && p.end && p.start >= p.end ? 'Окончание должно быть позже начала бэктеста.' : '');
    const valid = [...form.querySelectorAll('input,select')].every(input => input.validity.valid);
    const months = valid ? calendarMonths(p.start, p.end) : NaN;
    const goal = p.deposit * p.gain / 100 * months;
    const limit = p.deposit * p.loss / 100;
    const ready = valid && Number.isFinite(goal) && Number.isFinite(limit);
    find('#gain-hint').textContent = ready ? `От ${money(goal)} USDT за период` : 'Проверьте значения и период';
    find('#loss-hint').textContent = ready ? `До ${money(limit)} USDT` : 'Проверьте значения';
    find('#change-hint').textContent = form.elements.sensitivity.validity.valid
      ? `Пример · с 15 % до ${decimal.format(15 * (1 - p.sensitivity / 100))} %` : 'Укажите от 0 до 100%';
    for (const name of ['start', 'end']) {
      const input = form.elements[name];
      input.nextElementSibling.textContent = shortDate(input.value).replace(' ', '   ');
    }
    find('#sol-summary').hidden = !ready;
    find('#summary-error').hidden = ready;
    if (ready) {
      find('#summary-symbol').textContent = p.symbol.toUpperCase();
      for (const name of ['side', 'gain', 'loss', 'sensitivity']) {
        find('#summary-' + name).textContent = p[name];
      }
    }
    form.querySelector('[type=submit]').disabled = !ready || current?.active || pending || !synchronized;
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
      const value = result.local[metric];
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
    return `Агент ${strategy.agent} · ${strategy.id} · демо`;
  }

  function drawArchiveSummary() {
    const available = packageResults();
    const ranked = available.slice().sort((a, b) => resultSorters.net(a, b) || resultSorters.id(a, b));
    find('#sol-local-count').textContent = available.length;
    find('#sol-deal-count').textContent = available.reduce((total, result) => total + result.local.trades, 0);
    find('#sol-verified-total').textContent = 'из ' + available.length;
    find('#sol-verified-count').replaceChildren(available.filter(hasSavedVerification).length + ' ', find('#sol-verified-total'));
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
      body.innerHTML = `<tr><td class="quiet" colspan="4">${invalid ? 'Проверьте диапазоны фильтров.' : packageResults().length ? 'По этим диапазонам стратегий нет.' : 'Отчёт готов · 0 финалистов. Никто не прошёл отбор.'}</td></tr>`;
      return;
    }
    matched.sort((a, b) => order * (a.local[metric] - b.local[metric]) || resultSorters.id(a, b));
    body.innerHTML = matched.map((r) => {
      const expanded = r.runId === expandedStrategy;
      return `
        <tr class="${expanded ? 'selected' : ''}">
          <td><button type="button" data-strategy="${r.runId}" aria-controls="sol-detail-${r.runId}" aria-expanded="${expanded}" aria-label="${r.demo || !r.agent ? r.title : `Агент ${r.agent}, вариант ${r.version}, ${r.title}`}"><span class="strategy-marker" aria-hidden="true"></span>${r.demo || !r.agent ? r.title : `${r.agent} · ${r.title}`}</button><div class="quiet">${archiveRecordLabel(r) || (r.agent ? `Вариант ${r.version}` : r.id)} · ${r.grid}</div></td>
          <td>${r.local.trades}</td><td class="${r.local.net < 0 ? 'loss' : ''}">${money(r.local.net)}<div class="quiet">${decimal.format(r.local.monthly)}%/мес.</div></td><td>${decimal.format(r.local.mpu)}%<div class="quiet">${money(r.local.floatingLoss)} USDT</div></td>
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
        <td>${hasSavedVerification(r) ? 'Есть демоотчёт' : 'Без сверки'}</td>
        <td class="${r.local.net < 0 ? 'loss' : ''}">${money(r.local.net)}<div class="quiet">${decimal.format(r.local.monthly)}%/мес.</div></td>
        <td>${decimal.format(r.local.mpu)}%<div class="quiet">${money(r.local.floatingLoss)} USDT</div></td>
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
      // Сворачиваем строго x[0] > x[1] > x[2] или последовательность обратного порядка.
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
    // Значения движка по умолчанию применимы только к сохранённой конфигурации симулятора. Обязательные поля затрат задаются явно.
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

  function hasSavedVerification(strategy) {
    return verification.has(strategy.runId + ':local');
  }

  function comparison(strategy, period) {
    const key = strategy.runId + ':' + period;
    const saved = verification.has(key);
    const sample = strategy[period];
    const selection = period === 'local';
    const dates = selection ? strategy.dates : periodLabel(sample);
    const difference = selection && strategy.version === 1;
    const status = !saved ? 'Сверка не запускалась' : difference ? '1 расхождение' : 'Показатели совпали';
    const rows = [
      ['Чистая прибыль', sample.net, 0],
      ['МПУ', sample.floatingLoss, difference ? 0.1 : 0],
      ['Комиссии', sample.fees, 0],
      ['Закрыто сделок', sample.trades, 0],
    ].map(([label, value, delta], index) => {
      const format = index === 3 ? String : money;
      return `<tr class="${delta ? 'field-difference' : ''}"><th scope="row">${label}</th>
        <td>${format(value)}</td><td>${format(value + delta)}</td><td>${format(delta ? -delta : 0)}</td></tr>`;
    });
    return `<p class="quiet" aria-live="polite">Veles · демо · <span data-status>${status}</span></p>
      <button type="button" class="button button-secondary" data-verify-veles="${key}" aria-expanded="false"
        aria-controls="report-${period}">${saved ? 'Открыть отчёт' : 'Сверить в демо'}</button>
      <div id="report-${period}" hidden>
        <p>Демо · ${selection ? 'Период подбора' : 'Вся история'} · ${dates}</p>
        <div class="table-scroll" tabindex="0"><table>
          <thead><tr><th>Метрика</th><th>Локально</th><th>Veles</th><th>Разница</th></tr></thead>
          <tbody>${rows.join('')}</tbody>
        </table></div>
        <small>Суммы в USDT · разница = локальное значение − Veles. Условные данные без обращения к Veles и расхода квоты.</small>
      </div>`;
  }

  function periodPanel(strategy, period, pkg) {
    const sample = strategy[period];
    const selection = period === 'local';
    const rateMiss = sample.monthly < pkg.gain;
    const riskMiss = sample.mpu > pkg.loss;
    const row = (name, value, warning = '') => `<div><dt>${name}</dt>
      <dd class="${warning ? 'field-difference' : ''}">${value}${warning && ` · ${warning}`}</dd></div>`;
    return `<section class="panel sample">
      <h3>${selection ? 'Период подбора' : 'Вся доступная история'}</h3>
      <p class="quiet">${selection ? strategy.dates : periodLabel(sample)}</p>
      <b class="net-amount">${money(sample.net)} USDT</b>
      <p class="quiet">Чистая реализованная прибыль</p>
      <dl>
        ${row(`В месяц · от ${decimal.format(pkg.gain)}%`, decimal.format(sample.monthly) + '%', rateMiss ? 'ниже порога' : '')}
        ${row(`МПУ · до ${decimal.format(pkg.loss)}%`, `${money(sample.floatingLoss)} USDT · ${decimal.format(sample.mpu)}%`, riskMiss ? 'выше лимита' : '')}
        ${row('Закрыто сделок', sample.trades)}
        ${row('Плавающий результат остатка', sample.remainder === null ? 'Нет позиции' : money(sample.remainder) + ' USDT')}
      </dl>
      ${comparison(strategy, period)}
    </section>`;
  }

  function drawStrategyCard(strategy) {
    const model = describeRun(strategy);
    const pkg = packages.get(strategy.packageId);
    const { later, drop, local } = strategy;
    const changed = local.monthly * (1 - drop / 100);
    const exceeded = drop > pkg.sensitivity;
    find('#sol-catalog-detail').innerHTML = `
      <p>Демо · Veles · Cross · Полная свеча · пакет ${pkg.id} · депозит ${money(pkg.deposit)} USDT · капитал ${money(pkg.capital)} USDT · плечо ${Number(pkg.leverage)}× · реинвест ${Number(pkg.reinvest)}%</p>
      <p class="quiet">История контракта включает подбор на тех же настройках. Нарушения за историю не исключают финалиста.
        МПУ учитывает открытую позицию. Остаток не закрыт и не входит в реализованную прибыль.</p>
      <div class="samples">
        ${periodPanel(strategy, 'local', pkg)}
        ${periodPanel(strategy, 'history', pkg)}
      </div>
      <section class="panel stability">
        <h3>Устойчивость настроек</h3>
        <p>Изменение одного параметра на датах подбора · ${strategy.dates}</p>
        <p>${decimal.format(local.monthly)}% → ${decimal.format(changed)}% в месяц · снижение ${money(drop)}%
          при допуске ${decimal.format(pkg.sensitivity)}% · <b class="${exceeded ? 'field-difference' : 'profit'}">${exceeded ? 'выше допуска' : 'в пределах допуска'}</b></p>
        <h3>Независимая проверка</h3>
        <p>${later ? `После подбора, без перенастройки · ${periodLabel(later)} · ${later.monthly}% в месяц · МПУ ${later.mpu}%`
          : 'Для независимой проверки на более поздних неиспользованных данных результата нет'}</p>
      </section>
      <section class="catalog-strategy-profile" aria-labelledby="sol-parameters-title">
        <h2 id="sol-parameters-title">Параметры стратегии</h2>
        ${strategyParameters(strategy, model, false)}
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

  function updateCatalogOptions() {
    const { period, symbol } = filters.elements;
    const prior = { period: period.value, symbol: symbol.value };
    const ready = [...packages.values()].filter(item => item.status === 'ready');
    period.replaceChildren(new Option('Все периоды', ''), ...ready.map(item => new Option(`${item.id} · ${periodLabel(item)}`, item.id)));
    const symbols = new Set(ready.map(item => item.symbol));
    symbol.replaceChildren(new Option('Все инструменты', ''), ...[...symbols].map(s => new Option(s, s)));
    period.value = prior.period;
    symbol.value = prior.symbol;
  }

  function openCatalog(id) {
    filters.reset();
    updateCatalogOptions();
    catalogPage = 1;
    lastCatalogStrategy = null;
    showCatalogList();
    drawCatalog();
    catalog.showModal();
    catalog.scrollTop = 0;
    if (id) openStrategy(id);
    else filters.elements.query.focus();
  }

  form.addEventListener('input', updateSummary);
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
      const key = verify.dataset.verifyVeles;
      const report = find('#' + verify.getAttribute('aria-controls'));
      if (!verification.has(key)) {
        verification.add(key);
        saveBrowserState();
        drawArchiveSummary();
        verify.parentElement.querySelector('[data-status]').textContent =
          report.querySelector('.field-difference') ? '1 расхождение' : 'Показатели совпали';
      }
      report.hidden = !report.hidden;
      verify.setAttribute('aria-expanded', String(!report.hidden));
      verify.textContent = report.hidden ? 'Открыть отчёт' : 'Скрыть отчёт';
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

  const states = Object.freeze({"Preparing":"Подготовка данных","MissingData":"Недостаточно данных","Starting":"Запуск координатора","Analysis":"Анализ","Recovery":"Восстановление","Completed":"Завершено","Error":"Ошибка","Cancelled":"Отменено","Checked":"Проверка пройдена","MarketReady":"Рынок завершён"});
  const api = '/api/v1/research';
  const cancel = find('#cancel');
  const progress = find('#progress-output');
  const stageNames = statistical => ['Анализ рынка','Анализ событий','Технический анализ',statistical?'Гипотезы и выводы':'Итоговые выводы'];
  const colors = ['#a2aec3','#72d9a8','#92adff','#ff98a7','#fcd34d'];
  const labels = ['○　Ожидает','✓　Завершён','●　Выполняется','!　Ошибка','Ⅱ　Выполняется · пауза'];
  const date = value => new Date(value).toLocaleString('ru-RU', {
    timeZone:'Europe/Moscow', dateStyle:'short', timeStyle:'short'
  });
  const period = p => date(p.start) + ' — ' + date(p.end);
  const title = find('#sol-progress-title');
  const message = document.createElement('p');
  message.setAttribute('role','alert');
  form.append(message);
  const login = find('#login');
  const dialog = document.getElementById('codex-login');
  const archive = find('#sol-strategies');
  const market = find('#market-result');
  let marketRequest = 0;
  let searchPanel;
  async function loadSearch(id) {
    const ticket = marketRequest;
    const valid = () => connected && ticket === marketRequest;
    const url = api+'/'+id+'/search';
    try {
      const response = await fetch(url,{cache:'no-store',headers:boundHeaders()});
      if(!valid() || response.status===404) return;
      if(response.status===401) return reset();
      if(!response.ok) throw Error();
      const data = await response.json();
      if(!valid() || data.id!==id) return;
      if(searchPanel?.id===id) return searchPanel.update(data);
      const root=document.createElement('section');
      root.id='lab11';
      root.setAttribute('aria-label','Исследование стратегий');
      progress.after(root);
      const update = mountStudySearch(root,data,async (ids,cancel=false)=>{
        if(!valid()) return;
        const result=await fetch(url+(cancel?'?cancel=true':''),{method:'POST',headers:boundHeaders({'Content-Type':'application/json'}),body:JSON.stringify(ids)});
        if(!valid()) return;
        if(result.status===401) return reset();
        if(!result.ok) throw Error();
        const run=await result.json();
        if(valid()) {
          accept(run);
          await loadSearch(id);
        }
      },async (query,signal,compare)=>{
        if(!valid()) throw Error();
        const result=await fetch(url+'/veles'+(compare?'?compare=true':''),{method:'POST',signal,cache:'no-store',
          headers:boundHeaders({'Content-Type':'application/json'}),body:JSON.stringify(query)});
        if(result.status===401) reset();
        const observation=await result.json().catch(()=>({}));
        if(!valid()) throw Error();
        if(!result.ok) throw Error(observation.reason || (result.status===409?'Прогон ещё не завершён':'Нет подтверждённого доступа к данным'));
        observation.current=async()=>valid() && (await fetch(url+'/veles/current',{method:'POST',signal,cache:'no-store',
          headers:boundHeaders({'Content-Type':'application/json'}),body:JSON.stringify(observation.ticket)})).ok && valid();
        return observation;
      });
      searchPanel={id,root,update};
    } catch {
      if(valid()) message.textContent='Не удалось получить результаты проверки гипотез.';
    }
  }

  function clearMarket() {
    searchPanel?.root.remove();
    searchPanel=null;
    progress.parentElement.querySelector('.technical')?.remove();
    market.stopNews?.();
    market.stopNews=null;
    marketRequest++;
    market.hidden = true;
    market.replaceChildren();
    market.onclick = null;
  }

  async function showMarket(id, navigate) {
    clearMarket();
    const ticket = marketRequest;
    const valid = () => connected && ticket === marketRequest;
    void loadSearch(id);
    try {
      const response = await fetch(api+'/'+id+'/market',{cache:'no-store',headers:boundHeaders()});
      if(!valid()) return;
      if(response.status===401) return reset();
      if(!response.ok) throw Error();
      const report = await response.json();
      if(!valid() || report.run !== id) return;
      drawMarket(report);
      market.hidden = false;
      void loadEvents(report,valid);
      if(navigate) find('#market-title').focus();
      void loadStructure(id,valid,navigate);
    } catch {
      if(!valid()) return;
      market.hidden = false;
      market.innerHTML = '<div class="panel" role="alert">Не удалось открыть сохранённый результат. <button type="button">Повторить</button></div>';
      market.querySelector('button').onclick = () => showMarket(id,navigate);
    }
  }

  async function loadStructure(id,valid,navigate) {
    try {
      const response=await fetch(api+'/'+id+'/technical',{cache:'no-store',headers:boundHeaders()});
      if(!valid() || response.status===404) return;
      if(response.status===401) return reset();
      if(!response.ok) throw Error();
      const data=await response.json();
      if(!valid() || data.result.structure.run!==id) return;
      drawStructure(data,navigate);
    } catch {
      if(valid()) progress.insertAdjacentHTML('afterend','<p class="technical" role="alert">Технический отчёт недоступен. Повторите открытие исследования.</p>');
    }
  }

  function drawStructure({result,labels:settings,statistics},navigate) {
    const {scales,end,symbol}=result.structure;
    const root=document.createElement('div');
    root.className='technical';
    progress.after(root);
    const number=x=>x==null?'—':x.toLocaleString('ru-RU',{maximumSignificantDigits:7});
    const row=(a,b)=>`<div class="pxrow"><span>${a}</span><b>${b}</b></div>`;
    const option=(id,text)=>`<option value="${escaped(id)}">${escaped(text)}</option>`;
    const trends=scales.map(s=>s.samples.at(-1));
    const latest=result.structure.comparisons.at(-1);
    const conflict=latest?.basicAgreement===false || latest?.filteredAgreement===false;
    const variants=(prefix,values,unit)=>values?.map((v,i)=>option(prefix+i,'Зоны · '+number(v)+unit)).join('') || '';
    const fallback=[...new Set(scales.flatMap(s=>s.zones.map(z=>z.rule)))].filter(k=>k!=='exact');
    root.innerHTML=`
      <div class="pxrow"><h2 tabindex="-1">Технический анализ · ${escaped(symbol)}</h2><span>Срез на ${date(end)} МСК</span></div>
      ${navigate?'<div class="pxgrid">'+stageNames(statistics).map((name,i)=>'<div class="pxbox"><strong>'+name+'</strong>'+(i===1 && result.newsGap?'Неполное покрытие':'✓ Завершён')+'</div>').join('')+'</div>':''}
      ${result.newsGap?'<p class="limitations">Покрытие новостей неполное. '+(scales.some(s=>s.warning)?'Есть ограничения истории свечей.':'Свечи периода доступны.')+'</p>':''}
      <div class="structure-grid">
        <section class="pxbox"><div class="pxrow"><h3>Цена и уровни</h3><div class="scales">${scales.map(s=>`<button type="button">${escaped(s.name)}</button>`).join('')}</div></div>
          <div class="pxrow"><strong class="quote"></strong><select aria-label="Представление уровней">${variants('a',settings?.atrZones,' ATR')}${variants('p',settings?.percentZones,'%')}${settings?'':fallback.map(k=>option(k,'Вариант '+k)).join('')}${option('exact','Точные уровни')}</select></div>
          <div class="plot"></div><details><summary>Как подтверждена поддержка</summary><div class="proof"></div></details>
        </section>
        <section class="pxbox"><h3>Тренды по масштабам</h3>
          <div class="trend"><span>Период</span><span>Базовый</span><span>С ATR</span></div>
          ${scales.map((s,i)=>`<div class="trend"><b>${escaped(s.name)}</b>${[trends[i]?.basic,trends[i]?.filtered].map(t=>`<span class="${t?.state==='Рост'?'rise':t?.state==='Снижение'?'fall':''}">${escaped(t?.state||'Нет данных')}</span>`).join('')}</div>`).join('')}
          ${conflict?'<p class="limitations">↕ Оценки масштабов различаются</p>':''}
          ${trends.some(t=>t?.agree===false)?'<p class="limitations">Базовая оценка и фильтр ATR расходятся</p>':''}
          <p>${settings?'Окно '+settings.window+' свечей · ATR '+settings.period+' × '+number(settings.multiplier):'Сохранённые варианты · конфигурация изменилась'}</p>
          ${scales.filter(s=>s.warning).map(s=>'<div>'+escaped(s.name+' · '+s.warning)+'</div>').join('')}
        </section>
        <section class="pxbox"><div class="pxrow"><h3>Движения</h3><select aria-label="Способ разметки"></select></div><div class="metrics"></div></section>
        <section class="pxbox"><h3>Ближайшие уровни</h3><div class="bounds"></div></section>
      </div>
      ${result.utility?'<section class="pxbox utility"></section>':''}
      ${result.episodes?'<section class="pxbox episodes"></section>':''}
      <section class="pxbox"><div class="pxrow"><h3>Вывод координатора</h3><span>${result.newsGap?'Неполное покрытие новостей':'Все этапы завершены'}</span></div>
        <p>${escaped(result.conclusion)}</p></section>`;
    const [zones,moves]=root.querySelectorAll('select');
    if(settings?.atrZones.includes(0.5)) zones.value='a'+settings.atrZones.indexOf(0.5);
    const buttons=root.querySelectorAll('button');
    const set=(selector,html)=>{root.querySelector(selector).innerHTML=html};
    let selected=0;
    let part=0;
    function showUtility(scale) {
      const u=result.utility;
      if(!u) return;
      const panel=root.querySelector('.utility'), inventory=u.inventory[scale.name];
      const parts=['Пороги','Окна','Фильтр ATR','Зоны','Индикаторы'];
      const titles=['Разворот цены','Окно подтверждения','Фильтр движения','Уровни и зоны','Польза индикаторов'];
      const group=f=>f==='Разворот'?0:f==='Окно'?1:f.startsWith('Фильтр ')?2:f==='Зона'?3:4;
      const rows=u.rows.filter(r=>r.slice.scale===scale.name&&group(r.family)===part);
      const kind={bounce:'Отскок',exit:'Пробой',depth:'Откат'};
      const subset=u.anchors.filter(a=>a.slice.scale===scale.name);
      const mapping=new Map(subset.map((a,i)=>[a.id,inventory.features[i]]));
      const fields=data=>Object.entries(data).map(([k,v])=>row(escaped(k),number(v))).join('');
      const tabs=(list,index)=>list.map((n,i)=>'<button type="button" aria-pressed="'+(i===index)+'">'+escaped(n)+'</button>').join('');
      panel.innerHTML='<div class="pxrow"><h3>Полезность признаков</h3><span>✓ Расчёт завершён</span></div>'+
        '<nav aria-label="Сравнения">'+tabs(parts,part)+'</nav>'+
        '<div class="pxrow"><h3>'+titles[part]+'</h3><div class="timeframes">'+tabs(scales.map(x=>x.name),scales.indexOf(scale))+'</div></div>'+
        '<div class="pxrow"><span>'+escaped(symbol)+' · '+subset.length+' наблюдений</span><select aria-label="Срез"></select></div>'+
        '<div class="utility-data" aria-live="polite"></div>'+
        (u.restriction?'<p class="limitations">Только описание · '+escaped(u.restriction)+'</p>':'')+
        '<details><summary>Покрытие окон и зон</summary>'+inventory.windows.map(w=>row(w.width+' свечей · задержка '+w.delay,
          'Экстремумы '+w.peaks+' · старты '+w.ownStarts+' · несовпадения стартов '+w.differentStarts+' · смены '+w.changes+' · конфликты '+w.conflicts+' · доступно '+w.available)).join('')+
        '<p>Подходы только к зоне</p>'+fields(inventory.zoneOnly)+
        Object.entries(inventory.durations).map(([rule,values])=>row(escaped(rule)+' · отрезки '+values.length,
          'Средняя длительность, ч · '+number(values.length?values.reduce((a,b)=>a+b,0)/values.length/3600000:null))).join('')+'</details>';
      panel.querySelectorAll('nav button').forEach((button,i)=>button.onclick=()=>{
        part=i;showUtility(scale);panel.querySelector('nav [aria-pressed=true]').focus({preventScroll:true});
      });
      panel.querySelectorAll('.timeframes button').forEach((button,i)=>button.onclick=()=>{
        buttons[i].click();panel.querySelector('.timeframes [aria-pressed=true]').focus({preventScroll:true});
      });
      const slice=panel.querySelector('select');
      const target=panel.querySelector('.utility-data');
      if(!rows.length){
        slice.remove();
        target.textContent=part===0&&!['M15','H1'].includes(scale.name)?'Развороты доступны на M15 и H1.':'Нет исходных наблюдений.';
        return;
      }
      const grouped=new Map();
      for(const r of rows){
        const key=JSON.stringify(r.slice)+(part===2?r.family:'');
        if(!grouped.has(key)) grouped.set(key,[]);
        grouped.get(key).push(r);
      }
      const choices=[...grouped.values()];
      slice.innerHTML=choices.map(([{slice:s,family}],i)=>option(i,(part===2?'Окно '+family.split(' ')[1]+' · ':'')+
        kind[s.kind]+(s.up?' ↑':' ↓')+' · H '+s.h+' · '+number(s.parameter)+(s.kind==='depth'?'%':' ATR')+
        ' · '+(s.market==='?'?'Режим неизвестен':s.market))).join('');
      const card=u.card?JSON.parse(u.card.request):{};
      function label(r){
        const id=r.variant, n=Number(id.slice(1));
        if(part===3){
          const value=id[0]==='p'?card.widthsPercent?.[n]:card.widthsAtr?.[n];
          return value==null?escaped(id):number(value)+(id[0]==='p'?'% цены':' ATR');
        }
        return part===4?escaped(id):number(Number(id))+['%',' свечи',' ATR'][part];
      }
      const signed=v=>v==null?'—':(v>0?'+':'')+number(v);
      function display(){
        const batch=choices[Number(slice.value)];
        const ranges=[...new Set(batch.filter(r=>r.range).map(r=>r.range.map(x=>number(x)+'%').join(' и ')))];
        const max=Math.max(...batch.map(r=>Math.abs(r.blocks[3].gain||0)))||1;
        const table=batch.map(r=>{
          const early=r.blocks.slice(0,3).map(b=>b.gain);
          const late=r.blocks[3].gain;
          const bar=late==null?'':'<span class="meter"><i class="'+(late<0?'negative':'')+'" style="width:'+Math.abs(late)/max*100+'%"></i></span>';
          return '<tr class="'+(r.range||r.candidate?'keep':'')+'"><td>'+label(r)+(r.range?'<small>Устойчиво</small>':r.candidate?'<small>Кандидат</small>':'')+
            '</td>'+(part===0?'<td>'+number(r.rank)+'</td>':'')+'<td>'+signed(early.includes(null)?null:Math.min(...early))+'</td><td>'+bar+signed(late)+'</td></tr>';
        });
        if(part>=1&&part<=3){
          const ref=['','5 свечей','Без фильтра','Точная цена'][part];
          table.splice(part===1?1:0,0,'<tr><td>'+ref+'</td><td>База</td><td>База</td></tr>');
        }
        const note=ranges.length?'Устойчивые точки — '+ranges.join(', ')+'. Промежуточные значения не проверялись.':
          batch.every(r=>r.blocks.every(b=>b.gain==null))?'Недостаточно данных для сравнения. Все варианты сохранены.':
          part===0?'Устойчивых соседних порогов нет.':'Для подтверждения эффекта нужна статистическая проверка.';
        target.innerHTML='<table><thead><tr><th>Вариант</th>'+(part===0?'<th>Место</th>':'')+
          '<th>Подбор</th><th>Проверка</th></tr></thead><tbody>'+table.join('')+'</tbody></table>'+
          '<p>'+note+'</p><p>Положительное число означает снижение ошибки прогноза. Прочерк — нет оценки.</p>'+
          '<details class="calculation"><summary>Как получены оценки</summary><p>Подбор — минимум за три ранних блока. Проверка — отложенная часть с '+date(u.cuts[4])+
          '. Для каждого блока указано общее покрытие из полного числа наблюдений. Индикаторы сравниваются каждый со своей базой.</p>'+
          batch.map(r=>'<details><summary>'+label(r)+'</summary>'+
            (r.reason?'<p>'+escaped(r.reason)+'</p>':'')+r.blocks.map(b=>
              '<details><summary>'+(b.block===4?'Отложенная часть':'Блок '+b.block)+' · выигрыш '+number(b.gain)+' · '+b.common+' из '+b.total+'</summary>'+
              row('Ошибка базы / варианта',number(b.baseLoss)+' / '+number(b.loss))+
              row('Выигрыш на парном покрытии',signed(b.pairGain))+
              row('Собственное / парное / общее покрытие',[b.available,b.matched,b.common].join(' / '))+
              row('Группы / без полной разметки',b.groups+' / '+b.unmarked)+
              (b.reason?'<p>'+escaped(b.reason)+'</p>':'')+fields(b.excluded)+fields(b.sensitivity)+
              b.pairs.map(p=>{
                const a=u.anchors[p.id],f=mapping.get(p.id);
                const candle=scale.samples[a.sample].bar;
                const price=bar=>[bar.open,bar.high,bar.low,bar.close].map(number).join(' / ');
                return '<details><summary>'+date(a.time)+' · группа '+p.group+(p.common?'':' · только пара')+'</summary>'+
                  row('Правила',escaped(card.rules||result.structure.rules))+
                  row('Признак · база / вариант',number(p.reference)+' / '+number(p.observed))+
                  row('Контекст',escaped(p.context||'—'))+
                  row('Свеча / запись',a.sample+' / '+a.source)+row('Прогноз доступен',date(a.decision))+
                  row('Старт · O / H / L / C',price(candle))+
                  row('Событие известно',date(a.eventKnown))+
                  (f.sample!==a.sample&&f.sample>=0?row('Свеча признаков · '+f.sample,price(scale.samples[f.sample].bar)):'')+
                  '<details><summary>Свечи исхода</summary>'+scale.samples.slice(a.sample+1,a.sample+1+a.slice.h)
                    .map(x=>row(date(x.bar.time),price(x.bar))).join('')+'</details>'+
                  row('Вероятность базы / варианта',number(p.forecast.base)+' / '+number(p.forecast.value))+
                  row('Исход',a.answer?'Да':'Нет')+row('Известен к',date(a.known))+
                  row('RSI / ATR, %',number(f.indicators.rsi)+' / '+number(f.indicators.relative))+'</details>';
              }).join('')+'</details>').join('')+'</details>').join('')+'</details>';
      }
      slice.onchange=display;
      display();
    }
    function showEpisodes(scale) {
      const study=result.episodes, data=study?.scales[scale.name];
      if(!data) return;
      const panel=root.querySelector('.episodes');
      const pct=x=>x==null?'не определено':number(100*x)+'%';
      const when=i=>i==null?'—':date(scale.samples[i].bar.known);
      const zoneById=new Map(scale.zones.map(z=>[z.version,z]));
      const kind=id=>zoneById.get(id)?.rule;
      const yes=x=>x==null?'неизвестно':x?'да':'нет';
      const names=['Выход','Закрытие','Два закрытия'];
      const fmt=x=>x==null?'—':number(x);
      const rule=zones.value;
      const matches=data.bounces.filter(b=>kind(scale.contacts[b.contact].version)===rule);
      const events=data.exits.filter(x=>kind(x.edge)===rule);
      const count=new Set(data.depths.map(d=>d.pivot)).size;
      const details=(title,body)=>'<details><summary>'+title+'</summary>'+body+'</details>';
      const links=study.links.filter(l=>l.scale===scale.name);
      panel.innerHTML='<div class="pxrow"><h3>Исходы · '+escaped(scale.name)+'</h3><span>Групп во всём исследовании · '+study.groups+'</span></div>'+
        (scale.samples.length?'':'<p>Нет доступных свечей.</p>')+
        '<p>Зоны по выбору на графике. Пороги одного движения связаны. Время указано по Москве.</p>'+
        row('Откаты · опоры / отметки',count+' / '+data.depths.length)+
        row('Подходы / записи реакций',new Set(matches.map(x=>x.contact)).size+' / '+matches.length)+
        row('Пробои / проколы',events.filter(e=>!e.wick).length+' / '+events.filter(e=>e.wick).length)+
        '<p>Доли описательные. Неизвестные исходы показаны отдельно. Прочерк означает отсутствие оценки.</p>';
      function list(title,items,render) {
        const part=document.createElement('details');
        part.innerHTML='<summary>'+title+' · '+items.length+'</summary><div></div>';
        panel.append(part);
        const box=part.querySelector('div');
        let offset=0;
        function page(){
          box.innerHTML=items.slice(offset,offset+8).map(render).join('') || 'Нет наблюдений';
          if(items.length<=8) return;
          const nav=document.createElement('div');
          nav.className='pxrow';
          for(const [text,delta] of [['Назад',-8],['Далее',8]]){
            const button=document.createElement('button');
            button.type='button';
            button.textContent=text;
            button.disabled=offset+delta<0 || offset+delta>=items.length;
            button.onclick=()=>{offset+=delta;page()};
            nav.append(button);
          }
          box.append(nav);
        }
        part.ontoggle=()=>{if(part.open && !box.childElementCount)page()};
      }
      list('Восстановление и возврат',data.rates.filter(g=>g.rule==='depth'||g.rule===rule),g=>
        '<h4>'+(g.threshold==null?'Пробой '+(g.up?'вверх':'вниз'):'Откат от '+(g.up?'вершины':'впадины')+' · '+fmt(g.threshold)+'%')+'</h4>'+
        g.distribution.rates.map(r=>row(r.h+' св. · да / нет / неизвестно',r.yes+' / '+r.no+' / '+r.unknown)+
          row('Известные · '+r.full+' наблюд.',pct(r.completeRate))+row('Полные окна · '+r.completeWindows,pct(r.fullRate))+row('Границы доли',pct(r.lower)+' – '+pct(r.upper))+
          row('С середины выборки',pct(r.laterHalf))).join('')+
        (g.distribution.limitation?'<p>'+escaped(g.distribution.limitation)+'</p>':
          row('Срок 25 / 50 / 75%',[g.distribution.q25,g.distribution.q50,g.distribution.q75].map(fmt).join(' / ')))+
        details('Под наблюдением',g.distribution.atRisk.map(r=>row('Свеча '+r.step+' · осталось '+r.remaining,
          'исходов '+r.hits+' · делистингов '+r.delisted+' · обрывов '+r.lost+(r.probability==null?'':' · '+pct(r.probability)))).join('')));
      list('Откаты',data.depths,d=>details(when(d.recovery.start)+' · '+fmt(d.threshold)+'%',row('Опора',fmt(scale.points[d.pivot].price))+
        row('Глубина',fmt(d.percent)+'% · '+fmt(d.units)+' ATR')+row('До отметки',d.declineBars+' св.')+
        row('Восстановление',d.recovery.hit==null?'нет к концу наблюдения':when(d.recovery.hit)+' · '+d.recovery.delay+' св.')+
        row('Неблагоприятный ход',fmt(d.adverse)) + row('Последняя свеча',when(d.recovery.last))));
      list('Пробои · возврат и ход',data.matrix.filter(m=>m.rule===rule),m=>row((m.up?'↑':'↓')+' '+m.h+' св. · '+fmt(m.a)+' ATR',
        'возврат '+yes(m.returned)+' · ход '+yes(m.reached)+' · '+m.count));
      list('Выходы и проколы',events,e=>details(when(e.start)+' · '+(e.wick?'прокол':e.opposite==null?'без коридора':'пробой')+(e.up?' ↑':' ↓'),
        row('Превышение',fmt(e.percent)+'% · '+fmt(e.units)+' ATR')+row('Возврат',when(e.return?.hit))+
        row('Внутри подряд',e.inside)+row('Повторный тест',when(e.retest))+
        e.paths.map(p=>row(p.h+' св. · до возврата / весь срок',fmt(p.extra)+' / '+fmt(p.fullExtra))).join('')));
      list('Отскоки',matches,b=>details(when(b.start)+' · '+b.h+' св. · '+fmt(b.b)+' ATR',
        row('Цель',fmt(b.target))+row('Реакция',yes(b.reaction))+b.methods.map((m,i)=>row(names[i],
          (m.classification||'неизвестно')+' · '+when(m.signal?.index))+
          (m.signal?row('После подтверждения',fmt(m.signal.favorable)+' · '+fmt(m.signal.percent)+'%')+row('Цель '+fmt(m.signal.goal),yes(m.signal.continued)):'')).join('')));
      const comparisons=data.comparisons.filter(c=>c.rule===rule);
      list('Сравнение подтверждений',comparisons,c=>details(c.h+' св. · '+fmt(c.b)+' ATR · '+c.scores.map(s=>names[s.method]).join(' / '),
        row('Общие касания',c.n+' из '+c.total)+row('Исключено по методам',c.excluded.join(' / '))+
        (c.n===0?'<p>Нет общих известных касаний</p>':'')+
        c.reasons.map((reasons,i)=>Object.entries(reasons).map(([k,n])=>row(names[c.scores[i].method]+' · '+
          ({ATR:'нет ATR',order:'неизвестен порядок',incomplete:'неполное окно'})[k],n)).join('')).join('')+
        c.scores.map(s=>'<h4>'+names[s.method]+'</h4>'+row('TP / FP / FN / TN',[s.tp,s.fp,s.fn,s.tn].join(' / '))+
          row('Precision / Recall',pct(s.precision)+' / '+pct(s.recall))+
          (c.n && s.tp+s.fp===0?'<p>Precision не определена · нет своевременных или ложных сигналов</p>':'')+
          (c.n && s.tp+s.fn===0?'<p>Recall не определён · нет реакций</p>':'')+
          s.loss.map((v,i)=>{const w=settings?.costs?.[i];return row('Ошибка · '+(w?w.miss+':'+w.falseSignal:'вариант '+(i+1)),fmt(v))}).join('')+
          row('Задержка · свечи',fmt(s.delay))+row('Без сигнала / поздно',s.missing+' / '+s.late)+
          row('Продолжение',s.achieved+' из '+s.followed)+row('Ход по / против',fmt(s.favorable)+' / '+fmt(s.adverse))).join('')+
        c.pairs.map((p,i)=>row('Δ '+names[p.left]+' − '+names[p.right],c.differences[i].map(fmt).join(' / '))).join('')+
        c.pairs.map(p=>row(names[p.left]+' / '+names[p.right],p.state==='equal'?'равны всегда':p.state==='none'?'нет положительной точки':'r = '+fmt(p.numerator/p.denominator))).join('')+
        c.order.map(o=>row(o.from===o.to?'r = '+fmt(o.at):fmt(o.from)+' < r < '+(o.to==null?'∞':fmt(o.to)),
          o.order.map(set=>set.map(k=>names[k]).join(' = ')).join(' &lt; '))).join('')));
      list('Связи с исходными свечами',links,l=>row(({depth:'Откат',bounce:'Отскок',exit:'Выход'})[l.kind]+' №'+(l.index+1),
        date(l.start)+' – '+date(l.end)+' · группа '+l.group));
    }
    function select(i) {
      selected=i;
      buttons.forEach((b,j)=>b.setAttribute('aria-pressed',String(i===j)));
      const previous=moves.value;
      moves.innerHTML=scales[i].coverage.map(({rule})=>option(rule,rule==='basic'?'Экстремумы':rule==='atr'?'Фильтр ATR':
        settings?'Разворот '+number(settings.reversals[Number(rule.slice(1))])+'%':'Вариант '+rule)).join('');
      if([...moves.options].some(o=>o.value===previous)) moves.value=previous;
      moves.hidden=!moves.options.length;
      paint();
    }
    function paint() {
      const s=scales[selected], bars=s.samples.slice(-56).map(t=>t.bar), price=bars.at(-1)?.close;
      showEpisodes(s);
      showUtility(s);
      const active=s.zones.filter(z=>z.until==null && z.rule===zones.value);
      function nearest(top) {
        return active.filter(z=>z.top===top && (top?z.upper>=price:z.lower<=price))
          .sort((a,b)=>top?a.lower-b.lower:b.upper-a.upper)[0];
      }
      const support=nearest(false), resistance=nearest(true);
      const range=z=>!z?'Нет данных':number(z.lower)+(z.lower===z.upper?'':' – '+number(z.upper));
      const info=(title,z)=>row(title,range(z))+(z?`<p>Возраст ${number(Math.floor((end-z.since)/3600000))} ч · Отскоков ${z.bounces}</p>`:'');
      set('.quote',number(price)+' USDT');
      set('.bounds',info('Поддержка',support)+info('Сопротивление',resistance));
      const point=support && s.points.find(p=>p.time===support.members[0]&&!p.top);
      set('.proof',point?row('Минимум · '+s.name,number(point.price))+row('Закрытие опорной свечи',date(point.time+s.interval))+row('Подтверждение',date(point.known)):
        support?row('Опора из прогрева',date(support.members[0]+s.interval))+row('Доступность зоны',date(support.known)):'Нет подтверждённой поддержки');
      const c=s.coverage.find(x=>x.rule===moves.value);
      const last=s.legs.findLast(l=>l.rule===moves.value);
      set('.metrics',!c?'Разметка движений доступна на H1 и M15.':row('Завершено за период · '+s.name,c.completed)+
        row('Текущее движение',last&&!last.complete&&!last.interrupted?(last.direction>0?'Открыто ↑':'Открыто ↓'):'Не определено')+
        row('Без разметки',c.missingPercent==null?'Нет данных':number(Math.round(c.missingPercent*100)/100)+'%')+
        row('Связанные группы',c.groups)+'<p>Пересекающиеся движения H1 и M15 учтены вместе.</p>');
      if(!bars.length) {set('.plot','Нет полных свечей');return}
      const lo=Math.min(...bars.map(b=>b.low),support?.lower??price);
      const hi=Math.max(...bars.map(b=>b.high),resistance?.upper??price);
      const y=x=>172-160*(x-lo)/(hi-lo||1);
      const band=(z,color)=>!z?'':`<rect x="0" y="${y(z.upper)-1}" width="560" height="${y(z.lower)-y(z.upper)+2}" fill="${color}" opacity=".28"/><path d="M0 ${y(z.lower)}H560" stroke="${color}" stroke-dasharray="6 4"/>`;
      const chart=bars.map((b,i)=>{
        const x=(i+.5)*560/bars.length, open=b.open, color=b.close>=open?'#72d9a8':'#ff98a7';
        return `<path d="M${x} ${y(b.high)}V${y(b.low)}" stroke="${color}"/><rect x="${x-3}" y="${y(Math.max(open,b.close))}" width="6" height="${Math.max(1,Math.abs(y(open)-y(b.close)))}" fill="${color}"/>`;
      }).join('');
      set('.plot',`<svg viewBox="0 0 560 184" role="img" aria-label="Цена и ближайшие уровни">${[32,72,112,152].map(y=>'<path d="M0 '+y+'H560" stroke="#293547"/>').join('')}${band(support,'#72d9a8')}${band(resistance,'#ff98a7')}${chart}</svg>`+
        row(date(bars[0].time),date(bars.at(-1).closed))+`<div class="pxrow"><span class="rise">Поддержка · ${range(support)}</span><span class="fall">Сопротивление · ${range(resistance)}</span></div>`);
    }
    buttons.forEach((b,i)=>b.onclick=()=>select(i));
    zones.onchange=moves.onchange=paint;
    select(Math.max(0,scales.findIndex(s=>s.name==='H1')));
    if(navigate) root.querySelector('h2').focus();
    else if(result.newsGap) {
      const flag=progress.querySelector('.pxgrid .pxbox:nth-child(2) span');
      if(flag) {flag.textContent='△ Неполное покрытие';flag.style.color=colors[4]}
    }
    if(statistics) drawHypotheses(root,statistics,result,number);
  }

  function drawHypotheses(root,{report,side,verdict,index,rules,slices,explorations},result,num) {
    const {settings,counts,count,cards,limits}=report;
    const {comparison,inference}=settings;
    const {start,end,symbol,scales}=result.structure;
    const names=['Преимущество подтверждено','Преимущество не подтверждено','Гипотеза опровергнута','Недостаточно данных'];
    const tones=['rise','neutral','fall','limitations'];
    const text=escaped;
    const box=document.createElement('section');
    box.className='hypotheses';
    root.append(box);
    const q=s=>box.querySelector(s);
    const choices=verdict.directions.map((d,i)=>`<p><b>${i+1}. ${text(d.question)}</b> · ${d.card<0?'Предложение без расчёта':
      '<button type="button" data-card="'+d.card+'">Гипотеза №'+(d.card+1)+'</button>'}
      <br>${text(d.reason)}<br>Противоречия · ${text(d.conflicts)}<br>Пределы переноса · ${text(d.limits)}${d.fresh?'<br>Новое основание · '+text(d.fresh):''}<br>Пересмотр · ${text(d.revisit)}</p>`).join('');
    box.innerHTML=`
      <h2>Проверка рыночных гипотез</h2>
      <div class="pxrow"><span>${text(symbol)} · ${text(side)} · ${text(scales.map(s=>s.name).join(' / '))}</span>
      <span class="pxsub">${date(start)} – ${date(end)} МСК · Период подбора</span></div>
      <div class="pxbox lead"><div><strong>Вывод координатора</strong>${text(verdict.explanation)}</div>${choices}
        <div class="pxsub">${text([report.mode, ...limits].join(' · '))}</div></div>
      <div class="pxrow"><h3>Гипотезы · ${num(count)}</h3><button type="button" data-filter="-1">Все исходы</button></div>
      <div role="group" aria-label="Фильтр по результату" class="filters">${names.map((name,i)=>
        '<button type="button" data-filter="'+i+'"><b class="'+tones[i]+'">'+num(counts[i])+'</b>'+name+'</button>').join('')}</div>
      <div class="pxrow pxsub" aria-live="polite"><span class="shown"></span><span>Охват достаточен для ${num(report.sufficient)} из ${num(count)} сравнений</span></div>
      <div class="hyp-list"></div>
      <div class="pxrow pages"><button type="button">Назад</button><span></span><button type="button">Далее</button></div>
      <div class="pxsub foot">Ограничения · Проверена точность прогноза на данных подбора. Доходность стратегий не оценивалась.
        Период независимой проверки закрыт. ${text(limits.join('. '))}
        ${explorations.map(c=>'<p>Разведочная версия · '+text(JSON.parse(c.request).proposal)+'</p>').join('')}</div>`;
    const outcome=id=>cards[id]?.outcome??3;
    const ordered=index.map((_,id)=>id).sort((a,b)=>outcome(a)-outcome(b)||(cards[b]?.matched||0)-(cards[a]?.matched||0)||
      (cards[b]?.total||0)-(cards[a]?.total||0));
    const interval=x=>x?num(x.low)+' … '+num(x.high):'—';
    const values=map=>Object.entries(map).map(([k,v])=>text(k)+' · '+num(v)).join(', ')||'—';
    function card(id,opened) {
      const [s,r]=index[id], slice=slices[s], [family,variant]=rules[r], k=outcome(id);
      const c=cards[id], decision=['Актуальность','Подтверждение'].includes(family);
      const target=({depth:'восстановление после отката',bounce:'отскок от уровня',exit:'продолжение пробоя'})[slice.kind];
      const groups=num(c?.groups??0)+' из '+num(c?.allGroups??0);
      const reason=c?[...c.reasons,...(k===3?limits:[])].join('. '):'Нет стартов в этом срезе. Оценка недоступна.';
      const main=c?.intervals[0], matches=c?.pairs??[];
      const question=decision?'Снижает ли правило потери при проверке уровня?':'Уточняет ли признак прогноз на '+target+'?';
      const factor=text(family+' · '+variant);
      const metric=decision?'потерь, ед.':'ошибки Брайера, ед.';
      return `<details class="hyp" data-id="${id}" name="hypothesis" ${opened?'open':''}>
        <summary><div class="pxrow"><span class="${tones[k]}">${names[k]}</span><span class="toggle"></span></div>
        <h3>№${id+1} · ${factor}. ${question}</h3>
        <div class="pxsub">${text(report.mode)} · ${text(slice.scale)} · ${slice.up?'рост':'снижение'} · ${text(slice.market==='?'?'Режим неизвестен':slice.market)} · ${slice.h} свечей · ${groups} групп</div></summary>
        <div class="inside"><div class="nums">
          <div>Снижение ${metric}<b>${num(c?.gain)}</b></div><div>Скорректированный интервал<b>${interval(main?.effect)}</b></div>
          <div>Порог δ<b>${num(comparison.effect||null)}</b></div><div>Охват групп<b>${groups}</b></div></div>
          <p>${text(reason)}${k===3?' Формальный вывод недоступен.':''}</p>
          <details class="more"><summary>Условия и расчёт</summary>
          База · ${text(matches[0]?.control||'см. условия карточки')}<br>Изменение · ${factor}<br>
          Цель · ${target}, параметр ${num(slice.parameter)}, ${slice.h} свечей, ${decision?'решение':'вероятность'}. Меньшая ошибка лучше.<br>
          Ошибка базы → варианта · ${num(c?.baseLoss)} → ${num(c?.variantLoss)}<br>
          Выигрыш по четырём участкам · ${c?c.parts.map(num).join(' / '):'—'}<br>
          ${text(c?.execution||"Не запускалась")} · Пар · ${num(c?.matched??0)} из ${num(c?.total??0)} (${num(c?.coverage==null?null:100*c.coverage)}%) · С общей разметкой · ${num(c?.marked)} · Групп · ${groups}<br>
          Блоков · ${num(main?.count)} · m · ${num(report.m)} · α · 0,05 · B · ${num(inference.repeats||null)}<br>
          Потери наблюдений · ${values(c?.excluded||{})}<br>
          ${family==='Актуальность'?'Потеря полезных · '+num(c?.lost)+' из '+num(c?.useful)+' · '+interval(main?.loss)+'<br>':''}
          Чувствительность · ${values(c?.checks||{})}<br>
          Длина блока, мс · ${c?.intervals.map(i=>num(i.length)+' → '+interval(i.effect)).join(' / ')||'не оценена'}<br>
          ${text(c?.evidence.join(' · ')||'')}
          <details class="more"><summary>Пример исходной пары</summary>
            ${matches.length?'<div class="pair"></div>':'Нет сопоставимой пары. '+text(reason)}</details>
          </details></div></details>`;
    }
    function pair(node,id,n) {
      const pairs=cards[id].pairs, p=pairs[n], a=result.utility.anchors[p.id];
      node.innerHTML=`O${p.id} · ${text(a.slice.scale)} · ${date(a.decision)} МСК · группа ${num(report.groups[p.id])}<br>
        Контроль · ${text(p.control)}<br>Прогноз или решение базы → варианта · ${num(p.baseline)} → ${num(p.variant)}<br>
        Исход · ${a.answer==null?'неизвестен':a.answer?'да':'нет'} · ${date(a.known)} МСК<br>
        Ошибки · ${num(p.left)} → ${num(p.right)}
        <div class="pxrow"><button type="button" ${n?'':'disabled'}>Предыдущая</button>
        ${num(n+1)} из ${num(pairs.length)}<button type="button" ${n+1<pairs.length?'':'disabled'}>Следующая</button></div>`;
      node.querySelectorAll('button').forEach((b,i)=>b.onclick=()=>pair(node,id,n+(i?1:-1)));
    }
    const list=q('.hyp-list'), pages=q('.pages'), size=20;
    function draw(filter=-1,page=0,focus=null) {
      const ids=filter<0?ordered:ordered.filter(id=>outcome(id)===filter);
      const visible=ids.slice(page*size,(page+1)*size);
      box.querySelectorAll('[data-filter]').forEach(b=>b.setAttribute('aria-pressed',String(+b.dataset.filter===filter)));
      q('.shown').textContent='Показано '+num(visible.length)+' из '+num(count)+' · подходит '+num(ids.length);
      list.innerHTML=visible.map(id=>card(id,id===(focus??visible[0]))).join('')||
        (count?'Нет гипотез с таким исходом. Выберите «Все исходы».':'Нет применимых срезов. '+text(limits.join('. ')));
      list.querySelectorAll('.hyp').forEach(el=>{
        const node=el.querySelector('.pair');
        if(node) pair(node,+el.dataset.id,0);
      });
      pages.hidden=ids.length<=size;
      pages.querySelector('span').textContent=num(page+1)+' / '+num(Math.ceil(ids.length/size));
      pages.querySelectorAll('button').forEach((b,i)=>{
        b.disabled=i?(page+1)*size>=ids.length:page===0;
        b.onclick=()=>draw(filter,page+(i?1:-1),ids[(page+(i?1:-1))*size]);
      });
      if(focus!=null) list.querySelector('[data-id="'+focus+'"] summary')?.focus();
    }
    box.querySelectorAll('[data-filter]').forEach(b=>b.onclick=()=>draw(+b.dataset.filter));
    box.querySelectorAll('[data-card]').forEach(b=>b.onclick=()=>{
      const id=+b.dataset.card;
      draw(-1,Math.floor(ordered.indexOf(id)/size),id);
    });
    draw();
  }

  async function loadEvents(report,valid) {
    try {
      const res=await fetch(api+'/'+report.run+'/events',{cache:'no-store',headers:boundHeaders()});
      if(!valid()||res.status===404) return;
      if(res.status===401) return reset();
      if(!res.ok) throw Error();
      const data=await res.json();
      if(valid()) drawEvents(data,report.chart[0].points);
    } catch {
      if(valid()) market.insertAdjacentHTML('beforeend','<p role="alert">Не удалось открыть события. Повторите открытие отчёта.</p>');
    }
  }

  function drawEvents(data,points) {
    const box=document.createElement('article');
    box.className='panel news';
    market.append(box);
    const names=data.sourceNames??{};
    const name=s=>Object.hasOwn(names,s)?names[s]:s;
    const roleInfo=s=>{
      const role=data.roles?.find(r=>r.id===s);
      if(!role) return '';
      const label=role.trial?'Техническая проверка':
        ({primary:'Первоисточник в своей области',discovery:'Поиск и сверка',context:'Контекст'})[role.purpose];
      return ' · '+escaped(label)+' · '+escaped(role.limitations);
    };
    const date=t=>t==null?'неизвестно':new Date(t).toISOString().replace('T',' ').slice(0,19)+' UTC';
    const num=n=>n==null?'нет данных':n.toLocaleString('ru-RU',{maximumFractionDigits:2});
    const pair=(m,unit=' %')=>!m?'нет полного окна':num(m.price)+unit+' · '+num(m.volume)+(m.volume==null?'':unit);
    const all=data.events.slice().reverse();
    const versions=e=>e.fact.versions;
    const sources=e=>[...new Set(versions(e).map(v=>v.item.source))];
    const count=e=>new Set(versions(e).map(v=>v.item.url)).size;
    const title=e=>escaped(versions(e)[0].item.title);
    const channels=[...new Set(all.flatMap(sources))];
    box.innerHTML=`<h3>События и новости</h3>
      <p>Публикаций — ${all.reduce((s,e)=>s+count(e),0)} · Событий — ${all.length}</p>
      <p>${escaped(data.summary)}</p>
      ${data.explanation?`<aside>Вывод Codex · ${escaped(data.explanation)}</aside>`:''}
      <p>${date(data.start)} — ${date(data.end)} · Конец периода не включён</p>
      <details><summary>Покрытие источников и ограничения</summary>
      ${(data.acquisition||[]).map(c=>`<p>${escaped(name(c.source))} · Загрузка · ${escaped(c.status)}</p>`).join('')}
      ${data.coverage.map(c=>`<p>${escaped(name(c.source))}${roleInfo(c.source)} · ${escaped(c.status)}
        ${(c.windows||[]).map(w=>`<br>${date(w.from)} — ${date(w.until)}`).join('')}</p>`).join('')}
      <p>Интервалы выше ограничены последовательными завершёнными обходами. В остальное время покрытие не доказано.</p>
      <p>Пробелы не означают отсутствия событий. X, Telegram и агрегаторы не проверялись. Совпадение во времени не доказывает причинную связь.</p></details>
      <label>Источник <select><option value="">Все источники</option>${channels.map(s=>`<option value="${escaped(s)}">${escaped(name(s))}</option>`).join('')}</select></label>
      <div class="news-columns"><div class="news-list"></div><div class="news-detail" aria-live="polite"></div></div>`;
    const list=box.querySelector('.news-list'), detail=box.querySelector('.news-detail'), filter=box.querySelector('select');
    const chart=market.querySelector('.market-chart');
    let items=all, index=0;
    function select(i,focus=false) {
      index=i;
      const page=Math.floor(i/5), e=items[i];
      list.innerHTML=items.slice(page*5,page*5+5).map((entry,j)=>`
        <button type="button" data-entry="${page*5+j}" aria-pressed="${entry===e}">
        <small>${date(entry.fact.time)}</small><strong>${title(entry)}</strong>
        <small>${escaped(sources(entry).map(name).join(', '))} · Публикаций — ${count(entry)}</small></button>`).join('')+
        (items.length>5?`<div class="market-bar"><button type="button" data-page="-1" ${page?'':'disabled'}>Назад</button>
        ${page+1} / ${Math.ceil(items.length/5)}<button type="button" data-page="1" ${(page+1)*5>=items.length?'disabled':''}>Далее</button></div>`:'');
      chart.querySelectorAll('.news-pin').forEach(pin=>pin.remove());
      if(!e) return;
      if(focus) list.querySelector('[aria-pressed=true]').focus({preventScroll:true});
      const r=e.reaction;
      const confirmation=p=>{
        const c=p.confirmation;
        if(!c) return '';
        const i=versions(e).findIndex(v=>v.id===c.evidence);
        return i<0 ? ' · <span title="'+escaped(c.reason)+'">Требует подтверждения</span>'
          : ' · <a href="#news-proof-'+i+'" data-proof="'+i+'">Подтверждено первоисточником</a>';
      };
      detail.innerHTML=`<aside><h3 tabindex="-1">${title(e)}</h3>
        <p>Первая подтверждённая доступность · ${date(e.fact.time)}</p>
        ${(e.fact.phases||[]).map(p=>`<p>${escaped(p.phase)} · ${date(p.time)}${confirmation(p)}<br>До · ${pair(p.before)}<br>После · ${pair(p.after)}</p>`).join('')}
        <p>Bybit · Цена и объём</p><p>До события · ${pair(r.before)}<br>После · ${pair(r.after)}</p>
        ${r.comparisons.map(c=>`<p>${escaped(c.name)} · ${pair(c.value)}<br>Разница · ${pair(c.difference,' п. п.')}</p>`).join('')}
        <p>${e.mixed?'Смешанный эпизод. Исключён из общей статистики.':!r.after?'Окно неполное.':r.after.price>0?'После сообщения цена выросла.':r.after.price<0?'После сообщения цена снизилась.':'Цена не изменилась.'} Причинная связь не установлена.</p>
        <details><summary>Источники и расчёт</summary>
        ${versions(e).map((v,i)=>`<p id="news-proof-${i}" tabindex="-1"><a target="_blank" rel="noopener noreferrer" href="${escaped(v.item.url)}">${escaped(name(v.item.source))} · ${escaped(v.item.title)}</a><br>
        ${escaped(v.item.author)} · ${escaped(v.item.phase)}${roleInfo(v.item.source)}<br>Публикация · ${date(v.item.published)}<br>Событие · ${date(v.item.occurred)}<br>
        Доступность · ${date(v.available)}<br>Получено · ${date(v.observed)}<br>${escaped(v.proof)}<br>SHA-256 · ${escaped(v.id)}</p>`).join('')}
        <p>Полные часы UTC до и после сообщения. Цена — изменение от открытия к закрытию, объём — к предыдущему часу. Разница в процентных пунктах. Сопоставимых периодов — ${r.controls}. Контрольные даты · ${pair(r.placebo)}.</p></details></aside>`;
      detail.querySelectorAll('a[data-proof]').forEach(link=>{
        link.onclick=ev=>{
          ev.preventDefault();
          const proof=detail.querySelector('#news-proof-'+link.dataset.proof);
          proof.closest('details').open=true;
          proof.focus();
        };
      });
      markers();
    }
    function markers() {
      chart.querySelectorAll('.news-pin').forEach(pin=>pin.remove());
      const width=chart.clientWidth-58;
      if(width<=0||!items.length) return;
      const groups=[];
      items.forEach((entry,i)=>{
        const x=(entry.fact.time-points[0].time)/(points.at(-1).time-points[0].time||1);
        const left=Math.min(width-16,Math.max(16,(0.008+0.984*x)*width));
        const group=groups.at(-1);
        if(group&&group.left-left<34) group.ids.push(i);
        else groups.push({left,ids:[i]});
      });
      for(const {left,ids} of groups) {
        const pin=document.createElement('button');
        const current=ids.indexOf(index);
        const next=ids[(current+1)%ids.length];
        pin.type='button'; pin.className='news-pin';
        pin.textContent=ids.length>1?String(ids.length):'◆';
        pin.setAttribute('aria-pressed',String(current>=0));
        pin.setAttribute('aria-label','Открыть событие '+versions(items[next])[0].item.title);
        pin.style.left=(58+left)+'px';
        pin.onclick=()=>{select(next);detail.querySelector('h3').focus()};
        chart.append(pin);
      }
    }
    const resize=new ResizeObserver(markers);
    resize.observe(chart);
    market.stopNews=()=>resize.disconnect();
    filter.onchange=()=>{items=all.filter(e=>!filter.value||sources(e).includes(filter.value));select(0)};
    list.onclick=ev=>{
      const b=ev.target.closest('button');
      if(b&&!b.disabled) select(b.dataset.entry!=null?Number(b.dataset.entry):(Math.floor(index/5)+Number(b.dataset.page))*5,true);
    };
    select(0);
  }

  function drawMarket(report) {
    const coin = escaped(report.conditions.symbol.replace(/USDT$/,''));
    const number = new Intl.NumberFormat('ru-RU',{maximumFractionDigits:2,signDisplay:'exceptZero'});
    const pct = n => n==null ? 'Нет данных' : number.format(n)+' %';
    const palette = ['#92adff','#fcd34d','#72d9a8'];
    const chart = (lines,examples=false) => {
      const values = lines.flatMap(l=>l.points.map(p=>p.percent));
      const min=Math.min(-0.01,...values), max=Math.max(0.01,...values);
      const points=lines[0].points;
      const x = t=>8+984*(t-points[0].time)/(points.at(-1).time-points[0].time||1);
      const y = v=>8+184*(max-v)/(max-min);
      return `<div class="market-chart"><span>${pct(max)}</span><span>${pct(min)}</span>
        <svg viewBox="0 0 1000 200" preserveAspectRatio="none" role="img" aria-label="Изменение цены в процентах">
        <path d="M8 ${y(0)} H992" stroke="#667b96" stroke-dasharray="5 5"/>
        ${examples?'<path d="M500 0 V200" stroke="#acc6ff" stroke-dasharray="5 5"/>':''}
        ${lines.map((l,i)=>`<polyline vector-effect="non-scaling-stroke" stroke-width="2" fill="none" stroke="${l.color||palette[i]}" points="${l.points.map((p,j)=>[examples?8+984*j/(l.points.length-1):x(p.time),y(p.percent)].join(',')).join(' ')}"/>`).join('')}
        </svg></div><div class="market-labels">${examples?'<span>−'+hours+' ч</span><span>0</span><span>+'+hours+' ч</span>':'<span>'+date(points[0].time)+'</span><span>'+date(points.at(-1).time)+'</span>'}</div>`;
    };
    let hours=4, index=0;
    market.innerHTML=`<h2 id="market-title" tabindex="-1">Рынок и поведение ${coin}</h2>
      <p>${escaped(report.conditions.symbol)} · ${period(report.conditions)} МСК</p>
      <article class="panel"><h3>Как менялись цены за выбранный период</h3>
      <p>Изменение от первого общего закрытия, принятого за 0 %. ${escaped(report.source)}</p>
      <div class="market-legend">${report.chart.map((s,i)=>`<strong style="color:${palette[i]}">${escaped(s.symbol)} ${pct(s.points.at(-1).percent)}</strong>`).join('')}</div>
      ${chart(report.chart)}
      <details open><summary>Контекст до начала периода</summary>
      ${report.chart.map(s=>`<p>${escaped(s.symbol)} · Неделя ${pct(s.week)} · Месяц ${pct(s.month)}${s.gaps?' · Ранняя история неполна':''}</p>`).join('')}</details></article>
      <div class="panel market-bar"><strong>Горизонт сравнения</strong><div>${report.horizons.map(h=>`<button type="button" data-hours="${h.hours}">${h.hours} ч${h.observations?'':' ⚠'}</button>`).join('')}</div></div>
      <div id="market-cases"></div>`;
    function render(selectFirst) {
      const h=report.horizons.find(x=>x.hours===hours);
      for(const b of market.querySelectorAll('[data-hours]')) b.setAttribute('aria-pressed',String(+b.dataset.hours===hours));
      const cases=find('#market-cases');
      if(!h.observations) {
        cases.innerHTML=`<aside class="market-limit"><h3>Для ${hours} ч не хватает истории</h3>
        <p>Нет общего непрерывного окна для расчёта направлений ${coin}, BTC и ETH. Отсутствие наблюдений не означает нулевого движения.</p>
        ${report.horizons.filter(x=>x.observations).map(x=>`<button type="button" data-hours="${x.hours}">Показать ${x.hours} ч</button>`).join('')}</aside>`;
        return;
      }
      if(selectFirst) index=h.cells.findIndex(c=>c.count);
      const cell=h.cells[index], a=cell.analogs;
      const before=hours===1?'предыдущий час':'предыдущие '+hours+' часа';
      const after=hours===1?'следующий час':'следующие '+hours+' часа';
      const directions=['Рост','Боковик','Снижение'];
      const context='BTC — '+escaped(cell.btc.toLowerCase())+' · ETH — '+escaped(cell.eth.toLowerCase());
      const exampleLines=a.examples.map(e=>({...e,color:e.points.at(-1).percent<0?'#ff98a7':'#72d9a8'}));
      cases.innerHTML=`<article class="panel"><h3>Изменение ${coin} за ${before}</h3>
        <p>Выберите сочетание направлений BTC и ETH. В ячейке — медианное изменение ${coin} за ${hours} ч и число эпизодов в выбранном периоде.</p>
        <div class="market-map"><span>BTC / ETH</span>${directions.map(d=>'<span>'+d+'</span>').join('')}
        ${h.cells.map((c,i)=>`${i%3===0?'<span>'+directions[i/3]+'</span>':''}<button type="button" data-cell="${i}" aria-pressed="${index===i}" aria-label="BTC ${escaped(c.btc)}, ETH ${escaped(c.eth)}, ${pct(c.median)}, эпизодов ${c.count}" class="${c.median>0?'positive':c.median<0?'negative':''}"><b>${c.count?pct(c.median):'—'}</b><small>${c.count} эп.</small></button>`).join('')}</div>
        <aside><strong>Пояснение Codex · за тот же интервал</strong><p>${context}. ${cell.count?'Медианное изменение '+coin+' за '+hours+' ч составило '+pct(cell.median)+'.':'Нет наблюдений.'}</p>
        <p>Эпизодов — ${cell.count}. Доля времени — ${cell.share} %.</p></aside>
        <details><summary>Как читать проценты?</summary><p>Медиана — середина упорядоченного ряда. Каждое непрерывное сочетание учитывается один раз, по первой точке. Доля времени рассчитана по всем общим наблюдениям (${h.observations}).</p>
        ${h.matches.map(m=>`<p>Совпадение с ${escaped(m.symbol)} — ${m.observed} %, при независимости — ${m.independent} %.</p>`).join('')}
        <p>При соседних порогах меняется классификация наблюдений — ${h.sensitive}.</p></details></article>
        <article class="panel" aria-live="polite"><h3>Что означает выбранная ячейка</h3><p>${context} · Горизонт ${hours} ч</p>
        <aside><strong>Пояснение Codex · выбранный период</strong><p>${escaped(cell.explanation)}</p></aside>
        ${a.limit?`<aside class="market-limit"><h3>${cell.count?'Недостаточно похожих эпизодов':'Нет наблюдений'}</h3><p>${escaped(a.limit)}</p></aside>`:''}
        ${a.hypothesis?`<div class="market-conclusion"><strong>Вывод координатора</strong><span>Гипотеза</span></div>
        <h3>После похожих условий цена ${coin} чаще ${a.hypothesis==='рост'?'росла':'снижалась'}</h3>
        <p>За ${after} в прошлых случаях рост — ${a.up}, снижение — ${a.down}, без изменения — ${a.flat}. Неизвестных исходов — ${a.unknown}. Это наблюдение не доказывает устойчивость и не даёт прогноза.</p>
        <h3>Что происходило в ${after}</h3>${chart(exampleLines,true)}
        <div class="market-legend">${exampleLines.map(e=>`<span style="color:${e.color}">${date(e.time)} МСК · ${pct(e.points.at(-1).percent)}</span>`).join('')}</div>
        <p>Ноль — момент сравнения. Примеры показывают отдельные исходы, вывод учитывает всю выборку.</p>`:''}</article>`;
    }
    market.onclick=event=>{
      const button=event.target.closest('button');
      if(!button) return;
      if(button.dataset.hours) {
        hours=Number(button.dataset.hours);
        render(true);
        market.querySelector('[data-hours="'+hours+'"]').focus({preventScroll:true});
      } else if(button.dataset.cell!=null) {
        index=Number(button.dataset.cell);
        render(false);
        market.querySelector('[data-cell="'+index+'"]').focus({preventScroll:true});
      }
    };
    render(true);
  }
  const notice = find('#login-notice');
  const channel = new BroadcastChannel('research-session');
  let connected = false, epoch = 0, attempt = 0, live, waiting, binding;
  function boundHeaders(headers={}) {
    return binding ? {...headers,'X-Research-Attempt':binding} : headers;
  }
  async function auth(action) {
    const response = await fetch('/api/v1/auth/'+action, {method:'POST',headers:boundHeaders({'X-Research-Auth':'1'}),cache:'no-store'});
    if (!response.ok) throw Error();
    return [202,204].includes(response.status) ? {} : response.json();
  }
  function reset() {
    epoch++;
    attempt++;
    connected = false;
    binding = null;
    live?.close();
    dialog.close();
    dialog.replaceChildren();
    clearMarket();
    current = delivery = opened = waiting = null;
    rows = [];
    tab(0);
    catalog.close();
    renderHistory();
    progress.replaceChildren();
    progress.before(title);
    cancel.hidden = archive.hidden = notice.hidden = true;
    notice.textContent = message.textContent = '';
    pending = false;
    synchronized = true;
    login.classList.remove('ok');
    login.textContent = 'Войти в Codex';
    login.removeAttribute('title');
    find('#sol-batch-status').textContent = 'Ожидает запуска';
    updateSummary();
  }
  function authorized(state) {
    binding = state.attempt;
    connected = true;
    login.classList.add('ok');
    login.textContent = '●  Codex подключён';
    login.title = 'Выйти из Codex';
    archive.hidden = false;
    tab(0);
    connect();
  }
  async function sync() {
    reset();
    const version = epoch;
    try {
      const state = await auth('status');
      if (epoch===version && state.connected) authorized(state);
    } catch { if (epoch===version) message.textContent='Не удалось проверить подключение Codex.'; }
  }
  channel.onmessage = sync;
  window.addEventListener('pageshow', event=>{if(event.persisted) sync()});
  async function abortLogin() {
    const request = binding && auth('end');
    reset();
    if (!request) return;
    try {
      await request;
      channel.postMessage('changed');
    } catch {
      await sync();
      message.textContent='Состояние входа изменилось. Проверьте подключение.';
    }
  }
  dialog.oncancel = event=>{event.preventDefault(); void abortLogin()};
  function promptLogin(mode, body) {
    const sequence = ++attempt;
    const start = mode==='start';
    const p = start ? JSON.parse(body) : null;
    waiting = body;
    dialog.innerHTML = '<div class="tag"><span aria-hidden="true"><svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M5 11h14v10H5z M8 11V7a4 4 0 0 1 8 0v4 M12 15v2"/></svg></span><b>Codex · Вход через ChatGPT</b></div>'+
      '<h2 id="login-title"></h2><p></p><div class="hintbox"><b></b><span></span></div>'+
      '<div class="actions"><button type="button">Отмена</button><button type="button" class="primary">Войти через ChatGPT ↗</button></div>';
    const el = s=>dialog.querySelector(s);
    el('h2').textContent=start?'Войдите, чтобы начать исследование':mode==='archive'?'Войдите, чтобы открыть архив':'Подключите Codex';
    el('p').textContent=start?'Параметры формы сохранены. После входа мы автоматически начнём подготовку истории.':'Исследования и архив будут доступны в этом профиле браузера после входа.';
    el('.hintbox b').textContent=start?p.symbol+' · '+p.side:'Отдельная сессия браузера';
    el('.hintbox span').textContent=start?period(p)+' МСК':'Вход в других браузерах останется без изменений.';
    el('button').onclick=abortLogin;
    el('.primary').onclick=async()=>{
      el('.primary').disabled=true;
      try {
        const {url,code,attempt:id}=await auth('begin');
        if(sequence!==attempt) return;
        binding=id;
        channel.postMessage('changed');
        el('.tag b').textContent='Codex · Ожидаем подтверждения';
        el('h2').textContent='Подтвердите вход в ChatGPT';
        el('p').textContent='После подтверждения вернитесь на эту вкладку. Статус обновится автоматически.';
        el('.hintbox b').textContent='Одноразовый код · '+code;
        el('.hintbox span').textContent='Используйте код только на странице входа OpenAI.';
        const link=document.createElement('a');
        link.href=url; link.target='_blank'; link.rel='noopener noreferrer'; link.className='primary';
        link.textContent='Открыть ChatGPT ↗';
        el('.primary').replaceWith(link);
        link.focus();
        while(sequence===attempt) {
          await new Promise(resolve=>setTimeout(resolve,1500));
          if(sequence!==attempt) return;
          const state=await auth('poll');
          if(sequence!==attempt || !state.connected) continue;
          const actual=await auth('status');
          if(sequence!==attempt) return;
          if(!actual.connected || actual.attempt!==binding) return sync();
          const saved=waiting;
          reset();
          authorized(state);
          channel.postMessage('changed');
          if(saved) await submit(saved);
          else if(mode==='archive') archive.scrollIntoView();
        }
      } catch {
        if(sequence===attempt) {
          await abortLogin();
          message.textContent='Не удалось подтвердить вход в Codex. Повторите попытку.';
        }
      }
    };
    dialog.showModal();
  }
  login.onclick=()=>connected?abortLogin():promptLogin('header');
  find('a[href="#sol-strategies"]').addEventListener('click',event=>{
    if(!connected) {event.preventDefault();promptLogin('archive')}
    else if (!personal.hidden) tab(0);
  });
  function preparation(run) {
    const p=run.conditions, d=run.preparation;
    const items=[...new Set([p.symbol,'BTCUSDT','ETHUSDT'])];
    const count=d?.required || (Date.parse(p.end)-Date.parse(p.start))/60000;
    const total=items.length*count, fmt=n=>n.toLocaleString('ru-RU');
    const done=items.reduce((sum,key)=>sum+(d?.counts[key]||0),0), pct=Math.floor(done*100/total);
    const missing=run.state===states.MissingData, stopped=run.state===states.Cancelled;
    const ready=run.state===states.Starting, retry=d?.retry && !stopped && !run.cancelling;
    const bad=missing||d?.space||retry;
    const color=bad?'#ffb1bd':ready?'#68dbb3':stopped?'#eac789':'#a5beff';
    const status=run.cancelling?'Ожидание остановки':retry?'Bybit временно недоступен':d?.space?'Недостаточно места':!d&&!stopped?'Проверка истории':run.state;
    const cards=items.map(symbol=>{
      const value=d?.counts[symbol]||0, active=symbol===d?.symbol, ok=value===count;
      const label=ok?'Готово':!d?'Проверка':!active?'В очереди':retry?'Прервано':missing?'Пропуск':stopped||d?.space?'Остановлено':'Загрузка';
      return '<div class="pxbox" style="border-color:'+(active?color:'#293547')+'"><div class="pxrow"><strong>'+escaped(symbol)+'</strong><span style="color:'+(ok?'#68dbb3':active?color:'#94a3bb')+'">'+label+'</span></div>'+fmt(value)+' из '+fmt(count)+'</div>';
    }).join('');
    const msk=(v,year=false)=>new Date(v).toLocaleString('ru-RU',{timeZone:'Europe/Moscow',day:'numeric',month:'long',year:year?'numeric':undefined,hour:'2-digit',minute:'2-digit'}).replace(' г.','');
    const range=msk(p.start).split(',')[0]+' — '+msk(p.end,true);
    const sameTime=date(p.start).slice(-5)===date(p.end).slice(-5) && date(p.start).slice(6,10)===date(p.end).slice(6,10);
    const action=run.cancelling?'Останавливаем работу':stopped?'Загрузка остановлена. Проверенные свечи сохранены.':run.reason||
      (ready?'История готова. Ждём первое сообщение координатора.':!d?.symbol?'Проверяем сохранённые свечи и свободное место':
        (d.resumed?'Продолжаем загрузку ':'Загружаем ')+d.symbol+' с Bybit · '+msk(d.from)+' — '+msk(d.to)+' МСК');
    const note=missing?'Повторный запрос не устранил пропуск. Координатор не запущен.':ready?'Все инструменты проверены.':
      retry||stopped||d?.space?'Проверенные свечи сохранены. При повторном запуске загрузим только недостающие данные.':
      d?'Минутные свечи. Сохранённые данные учтены.':'Сверяем цены и объёмы по всем инструментам.';
    progress.innerHTML='<div class="pxrow"><div><div class="pxsub">'+escaped(p.symbol)+' · '+(sameTime?range:period(p))+' МСК · конец не включён</div></div><span class="pxflag" style="color:'+color+'">'+status+'</span></div>'+
      '<div class="pxgrid">'+cards+'</div><div class="pxbox"><div class="pxrow"><strong>Подготовка истории</strong><b>'+fmt(done)+' из '+fmt(total)+' свечей · '+pct+'%</b></div>'+
      '<div class="loading-action" style="color:'+(bad?color:'#f1f5fc')+'">'+escaped(action)+(retry?'<button id="restart" title="Перезапустить процесс" aria-label="Перезапустить процесс"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M20 11a8 8 0 1 0-2 6.4M20 4v7h-7"/></svg></button>':'')+'</div>'+
      '<div class="pxsub">'+note+'</div><div class="pxbar"><div style="width:'+pct+'%;background:'+color+'"></div></div></div>';
    if(retry) find('#restart').onclick=async event=>{
      const btn=event.currentTarget;
      btn.disabled=true;
      try {
        const response=await fetch(api+'/'+run.id+'/retry?version='+run.version,{method:'POST',headers:boundHeaders()});
        if(!response.ok) throw Error();
        await refresh();
      } catch {btn.disabled=false}
    };
  }
  function accept(run) {
    if (!run || run.version <= (current?.version || 0)) return;
    if(searchPanel?.id===run.id) {
      void loadSearch(run.id);
      if(run.state===states.MarketReady && market.hidden) void showMarket(run.id,false);
    }
    else if(run.state===states.MarketReady) void showMarket(run.id,false);
    else if(run.hasSearch && run.active && run.stage===3 && !run.session) {
      if(current?.id!==run.id) clearMarket();
      void loadSearch(run.id);
    }
    else if(current?.id!==run.id) clearMarket();
    current = run;
    const p = run.conditions;
    const preparing = [states.Preparing,states.MissingData].includes(run.state);
    const status = run.cancelling ? 'Ожидание остановки' : run.state;
    const color = [states.Error,states.MissingData].includes(status) ? 3 :
      status === states.Recovery ? 4 : status === states.Cancelled ? 0 : run.active ? 2 : 1;
    const known = run.total > 0 && run.done != null && run.done >= 0 && run.done <= run.total;
    const percent = known ? Math.round(run.done * 100 / run.total) : null;
    const stages = run.stage >= 0 ? '<div class="pxgrid">' + stageNames(run.apiVersion==='v8-hypotheses').map((name,i) => {
      const k = i < run.stage || status === states.Completed ? 1 : i === run.stage ? color : 0;
      return `<div class="pxbox" style="border-color:${k>1?colors[k]:'#293547'}"><strong>${name}</strong><span style="color:${colors[k]}">${labels[k]}</span></div>`;
    }).join('') + '</div>' : '';
    const action = run.cancelling ? 'Останавливаем работу' : run.reason || run.action ||
      (preparing ? 'Проверяем свечи и объёмы' : 'Сверяет условия исследования с сохранённой формой');
    const info = status === states.Error && run.action ? run.action : run.retryAt ? 'Повторная проверка ' + date(run.retryAt) + ' МСК' :
      status === states.Checked ? 'Тестовый запуск окончен. В архиве он не появится.' :
      status === states.Starting && !run.sequence ? 'Данные подготовлены. Ждём первое сообщение координатора.' : '';
    progress.innerHTML = `<div class="pxrow"><div><div class="pxsub">${escaped(p.symbol)} · ${escaped(p.side)} &nbsp; / &nbsp; ${period(p)} · МСК</div></div>
      <span class="pxflag" style="color:${colors[color]}">${escaped(run.conclusion && status===states.MarketReady?'Исследование завершено':status)}</span></div>
      ${stages}<div class="pxbox" style="margin-top:16px"><div class="pxrow"><strong>${preparing?'Подготовка истории':'Координатор'}</strong>
      <span>${known ? run.done+' из '+run.total+(run.stage>=2?' шагов · ':' эпизодов · ')+percent+'%' : ''}</span></div>
      <div style="font-size:16px;color:${color===3?colors[3]:'#f1f5fc'}">${escaped(action)}</div>
      ${info ? '<div class="pxsub">'+info+'</div>' : ''}
      ${known ? '<div class="pxbar"><div style="width:'+percent+'%"></div></div>' : ''}
      ${run.warning ? '<div class="pxsub" style="color:#fcd34d">'+escaped(run.warning)+'</div>' : ''}</div>`;
    if (!run.sequence && ([states.Preparing,states.MissingData,states.Starting,states.Cancelled].includes(status)||run.preparation?.space)) preparation(run);
    find('#sol-batch-status').textContent=status;
    notice.hidden=status!==states.Preparing || !!run.reason;
    notice.textContent=notice.hidden?'':'Подготовка истории · Проверяем свечи и объёмы для '+p.symbol+' и связанных инструментов';
    progress.firstElementChild.firstElementChild.prepend(title);
    cancel.hidden = !run.active;
    cancel.disabled = run.cancelling;
    updateSummary();
  }

  const heading = find('#results-heading');
  const header = heading.querySelector('header');
  heading.insertAdjacentHTML('afterbegin','<div class="archive-title"><button type="button" id="archive-demo">Открыть демо</button></div>');
  heading.firstChild.prepend(find('#sol-results-title'));
  header.insertAdjacentHTML('afterbegin','<nav class="tabs2"><button>Стратегии</button><button>Исследования</button></nav>');
  heading.insertAdjacentHTML('beforeend','<div class="metrics history-metrics"></div>');
  archive.insertAdjacentHTML('beforeend','<article class="panel results-panel" id="history-card"><div class="scroll"><table class="preview" id="history"></table></div></article><div id="personal-strategies"></div>');
  const personal = find('#personal-strategies');
  const demo = find('#archive-demo');
  let registryRequest = 0;
  function clearStrategies() {
    registryRequest++;
    personal.replaceChildren();
    personal.onclick = null;
  }
  function tab(index) {
    heading.querySelectorAll('.tabs2 button').forEach((el,i) => {
      el.classList.toggle('on',i===index);
      el.setAttribute('aria-pressed',String(i===index));
      el.onclick = () => tab(i);
    });
    const example = index === 2;
    demo.textContent = example ? 'К личному архиву' : 'Открыть демо';
    demo.onclick = () => tab(example ? 0 : 2);
    find('#sol-results-title').textContent = example ? 'Демонстрационные данные' : 'Архив исследований';
    find('#history-card').hidden = find('.history-metrics').hidden = index !== 1;
    for (const el of [find('#sol-package-results'),find('#sol-metrics'),header.querySelector('.bar'),find('#sol-package-status')])
      el.style.display = example ? '' : 'none';
    personal.hidden = index !== 0;
    clearStrategies();
    if (connected && !personal.hidden) loadStrategies();
  }
  async function loadStrategies() {
    const request = ++registryRequest;
    const valid = () => request === registryRequest && connected;
    personal.textContent = 'Загрузка стратегий…';
    try {
      const response = await fetch(api+'/strategies',{cache:'no-store',headers:boundHeaders()});
      if (!valid()) return;
      if (response.status === 401) return reset();
      if (!response.ok) throw Error();
      const items = await response.json();
      if (valid()) showStrategies(items);
    } catch {
      if (valid()) personal.textContent = 'Не удалось загрузить стратегии. Откройте вкладку ещё раз.';
    }
  }
  function showStrategies(items) {
    const none = 'Не найдены подходящие стратегии';
    const day = value => new Date(value).toLocaleDateString('ru-RU',{timeZone:'Europe/Moscow'});
    const pct = value => decimal.format(value)+'%';
    let selected = 0, active = 0;
    const back = [];
    const links = items.flatMap((run,r) => run.cards.map((card,c) => ({r,c,card})));
    const ref = (target,label) => target ? `<button class="jump" data-ref="${target.r},${target.c}">${label} · №${items[target.r].number} →</button>` : '';
    function detail(card) {
      const {idea,terms,decision,revision,finished,versionId} = card;
      const metrics = decision.metrics;
      const form = items[selected].form;
      const steps = idea.steps.map(step => [step.action,...step.all,
        ...Object.entries(step.parameters).map(([k,v])=>k+' = '+v)].map(escaped).join(' · ')).join('<br>');
      const related = links.filter(x => x.card.versionId === idea.parentId || x.card.idea.parentId === versionId);
      const history = related.map(target => {
        const previous = target.card.versionId === idea.parentId;
        return `<div class="event">Версия ${target.card.revision} · ${escaped(target.card.idea.change || 'Исходный вариант')}
          <small>${date(target.card.finished)} МСК · ${escaped(target.card.decision.reason)}</small>
          ${ref(target,previous ? 'Открыть исходную версию' : 'Перейти к улучшению')}</div>`;
      }).join('');
      return `<div class="detail"><small>Карточка стратегии · Версия ${revision}</small>
        <div class="line"><h4>${escaped(idea.name)}</h4>${badge(card)}</div>
        <p>${escaped(terms.interval)} · ${steps}</p>
        <small>Проверена в этом исследовании · ${date(finished)} МСК</small>
        <div class="measures">${[['Доходность за месяц',(metrics.monthlyReturn>0?'+':'')+pct(metrics.monthlyReturn)],['Макс. просадка',pct(metrics.drawdown)],['Сделок',metrics.trades]]
          .map(([label,value],i)=>`<div><small>${label}</small><b class="${i===0?(metrics.monthlyReturn>0?'accepted':metrics.monthlyReturn<0?'rejected':''):''}">${value}</b></div>`).join('')}</div>
        <p>${escaped(decision.reason)}</p>
        <details><summary>Условия проверки</summary>
          <p>${escaped(idea.hypothesis)}<br>${escaped(form.market)} · ${escaped(form.symbol)} · ${escaped(form.side)} · ${escaped(form.margin)}
          <br>${period(form)} МСК · ${escaped(terms.interval)}<br>Депозит ${form.deposit} USDT · капитал ${form.capital} USDT · плечо ${form.leverage}× · реинвестирование ${pct(form.reinvest)}
          <br>Цель ${pct(form.gain)} в месяц · МПУ ${pct(form.loss)} · чувствительность ${pct(form.sensitivity)}
          <br>Данные ${escaped(terms.dataVersion)} · ${escaped(terms.rules)} · расчёт ${escaped(terms.engineVersion)}
          <br>Комиссия ${pct(terms.feePercent)} · проскальзывание ${pct(terms.slippagePercent)}</p></details>
        <div class="history"><b>История версий</b><div class="event">Версия ${revision} · ${escaped(idea.change || 'Исходный вариант')}
          <small>№${items[selected].number} · ${date(finished)} МСК</small></div>${history}</div></div>`;
    }
    function badge(card) {
      return card.decision.rejected ? '<span class="rejected">Отклонена</span>' : '<span class="accepted">Прошла отбор</span>';
    }
    function draw() {
      if (!items.length) {
        personal.textContent = 'В личном архиве пока нет результатов поиска стратегий.';
        return;
      }
      const current = items[selected];
      const list = items.map(({number,form,finished,cards,checked,rejected},i) =>
        `<button class="run" data-run="${i}" aria-pressed="${selected===i}" aria-controls="strategy-detail">
          <span><b>${escaped(form.symbol)}</b><small>№${number} · ${escaped(form.side)}</small></span>
          <span><small class="mobile-label">Период анализа</small>${day(form.start)} – ${day(form.end)}</span>
          <span><small class="mobile-label">Дата</small>${date(finished)} МСК</span>
          <span>Проверено · ${checked}${checked ? '<small>Из них отклонено · '+rejected+'</small>' : ''}</span>
          <span class="${checked?'accepted':'empty'}">${checked?'Завершено':none}</span></button>`).join('');
      const cards = current.cards.map((c,i) =>
        `<button class="candidate" data-card="${i}" aria-pressed="${i===active}"><b>${escaped(c.idea.name)}</b><small>Версия ${c.revision}</small>${badge(c)}</button>`).join('');
      personal.innerHTML = `<div class="line"><b>Исследований · ${items.length}</b><small>С проверками · ${items.filter(x=>x.checked).length}</small></div>
        <div class="box"><div class="columns"><span>Инструмент</span><span>Период анализа</span><span>Дата ↓</span><span>Стратегии</span><span>Статус</span></div>${list}</div>
        <div id="strategy-detail" aria-live="polite">
          <div class="line"><h3>Стратегии · №${current.number}</h3><small>${escaped(current.form.symbol)} · ${escaped(current.form.side)} · ${date(current.finished)} МСК</small></div>
          ${back.length?'<button class="jump" data-back>← Назад к исследованию №'+items[back.at(-1)[0]].number+'</button>':''}
          ${cards ? '<div class="box split"><div>'+cards+'</div>'+detail(current.cards[active])+'</div>' :
            '<div class="box explanation"><h4>'+none+'</h4><p>Агент не нашёл ни одной стратегии, которая соответствует условиям исследования.</p><small>Новые проверки не запускались.</small></div>'}
        </div>`;
    }
    personal.onclick = event => {
      const button = event.target.closest('button');
      if (!button) return;
      const {run,card,ref} = button.dataset;
      if (run !== undefined) { selected = +run; active = 0; back.length = 0; }
      else if (card !== undefined) active = +card;
      else if (ref !== undefined) {
        back.push([selected,active]);
        [selected,active] = ref.split(',').map(Number);
      } else if (button.hasAttribute('data-back') && back.length) [selected,active] = back.pop();
      else return;
      draw();
      personal.querySelector(run !== undefined ? '[data-run="'+selected+'"]' : '[data-card="'+active+'"]').focus();
    };
    draw();
  }
  tab(0);
  let rows = [], opened = null;
  function renderHistory() {
    const full = rows.filter(r=>r.state!==states.MarketReady);
    const success = full.filter(r=>r.state===states.Completed).length;
    find('.history-metrics').innerHTML = ['Всего исследований','Завершено успешно','С ошибкой'].map((label,i)=>
      `<div><small>${label}</small><strong style="color:${['inherit',colors[1],colors[3]][i]}">${[full.length,success,full.length-success][i]}</strong></div>`).join('');
    const columns = ['Инструмент','Направление','Период бэктеста','Завершено, МСК ↓','Стратегии','Статус'];
    find('#history').innerHTML = '<thead><tr>'+columns.map(s=>'<th>'+s+'</th>').join('')+'</tr></thead><tbody>'+rows.map((r,i)=>{
      const p=r.conditions, fail=r.state===states.Error, open=opened===r.id;
      const partial = r.results.map(escaped).join(', ');
      const details = fail ? '<b>Этап — '+(stageNames(r.apiVersion==='v8-hypotheses')[r.stage] || 'запуск координатора')+'</b><br><span style="color:#ffb1bd">'+escaped(r.reason)+'</span>' + (partial ? '<br>'+partial : '') :
        partial || 'Ни одна стратегия не прошла отбор.';
      return `<tr data-row="${i}"><td><button aria-expanded="${open}"><span class="arrow">${open?'⌄':'›'}</span>${escaped(p.symbol)}</button></td>
        <td>${escaped(p.side)}</td><td>${period(p)}</td><td>${date(r.finished)}</td><td>${fail||r.state===states.MarketReady?'—':r.results.length}</td>
        <td><span class="pill ${fail?'bad':''}">${escaped(r.state)}</span></td></tr>` +
        (open ? `<tr class="detail"><td colspan="6">${details}<br>Депозит бота ${p.deposit} USDT · Капитал ${p.capital} USDT · Плечо ${p.leverage}× · Реинвестирование ${p.reinvest}%<br>
        Доходность ${p.gain}% в месяц · МПУ ${p.loss}% · Чувствительность ${p.sensitivity}% · Cross · Полная свеча</td></tr>` : '');
    }).join('')+'</tbody>';
  }
  find('#history').onclick = event => {
    const row = event.target.closest('[data-row]');
    if (!row) return;
    const item = rows[row.dataset.row];
    const id = item.id;
    if(item.state===states.MarketReady) return void showMarket(id,true);
    opened = opened===id ? null : id;
    renderHistory();
    find('#history [data-row="'+row.dataset.row+'"] button').focus({preventScroll:true});
  };
  function receive(run,ticket,signal) {
    accept(run);
    if (!ticket || !run || current?.id!==run.id || current.version!==run.version) return;
    void fetch(api+'/'+run.id+'/received',{method:'POST',headers:boundHeaders({'Content-Type':'application/json'}),
      body:JSON.stringify({ticket,version:run.version,signal})}).catch(()=>{});
  }
  async function refresh() {
    if(!connected) return;
    const version=epoch;
    try {
      const response = await fetch(api,{cache:'no-store',headers:boundHeaders()});
      if(response.status===401 && version===epoch) return reset();
      if (!response.ok) throw Error();
      const state = await response.json();
      if(version!==epoch) return;
      receive(state.current,response.headers.get('X-Delivery'),false);
      if (JSON.stringify(rows)!==JSON.stringify(state.archive)) {
        rows = state.archive;
        renderHistory();
      }
      synchronized = true;
    } catch { if(epoch===version) synchronized = false; }
    updateSummary();
  }
  function connect() {
    const url = new URL('/updates',location.href);
    url.protocol = location.protocol==='https:'?'wss:':'ws:';
    const version=epoch;
    const socket = live = new WebSocket(url);
    const send = frame => socket.send(JSON.stringify(frame)+'\x1e');
    let heartbeat;
    socket.onopen = () => {
      send({protocol:'json',version:1});
      heartbeat = setInterval(()=>send({type:6}),12000);
      refresh();
    };
    socket.onmessage = event => {
      if(version!==epoch) return;
      for (const raw of event.data.split('\x1e').filter(Boolean)) {
        const frame = JSON.parse(raw);
        if (frame.type===1 && frame.target==='snapshot') {
          receive(frame.arguments[0],frame.arguments[1],true);
          if (frame.arguments[0]?.active===false) refresh();
        }
      }
    };
    socket.onclose = () => {
      clearInterval(heartbeat);
      refresh();
      setTimeout(()=>{if(version===epoch && connected) connect()},2000);
    };
  }
  let delivery;
  form.addEventListener('submit',async event=>{
    event.preventDefault();
    if (pending || current?.active || !synchronized) return;
    const values = Object.fromEntries(new FormData(form));
    for (const field of ['start','end']) values[field] += '+03:00';
    const body = JSON.stringify(values);
    if(!connected) return promptLogin('start',body);
    await submit(body);
  });
  async function submit(body) {
    const version=epoch;
    pending=true;
    message.textContent='';
    updateSummary();
    if (delivery?.body!==body) delivery = {body,key:crypto.randomUUID()};
    try {
      const headers=boundHeaders({'Content-Type':'application/json','Idempotency-Key':delivery.key});
      const request = () => fetch(api,{method:'POST',headers,body});
      const response = await request().catch(error=>{if(epoch!==version) throw error; return request()});
      if(version!==epoch) return;
      if (response.status===422) message.textContent = Object.entries((await response.json()).errors)
        .map(([field,errors])=>field+' — '+errors.join(' ')).join(' ');
      else if (response.status===409) message.textContent = 'Уже идёт исследование или изменены условия повторного запроса.';
      else if (response.status===202) {
        const result=await response.json();
        if(version!==epoch) return;
        accept(result);
        title.focus({preventScroll:true});
        find('#sol-progress').scrollIntoView();
      } else throw Error();
      delivery = null;
    } catch { if(version===epoch) message.textContent = 'Не удалось получить ответ. Повторите отправку.'; }
    finally { if(epoch===version){ pending = false; await refresh(); } }
  }
  cancel.onclick = async () => {
    const version=epoch;
    try {
      const response = await fetch(api+'/'+current.id+'/cancel',{method:'POST',headers:boundHeaders()});
      if (!response.ok) throw Error();
      const result=await response.json();
      if(version===epoch) accept(result);
    } catch { message.textContent = 'Отмена не подтверждена. Повторите запрос.'; }
  };
  updateSummary();
  showSelectedPackage();
  renderHistory();
  sync();
  setInterval(refresh,15000);
})();
