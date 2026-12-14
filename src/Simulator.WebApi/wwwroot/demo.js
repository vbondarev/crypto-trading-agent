// Deterministic UI fixtures. No imported strategies or backtest results.
function createDemo() {
  return ['SOLUSDT', 'XRPUSDT', 'SOLUSDT'].map((symbol, i) => ({
    id: String(701 + i), status: 'ready', symbol, side: i === 1 ? 'SHORT' : 'LONG',
    start: '2026-0' + (6 - i) + '-01T00:00', end: '2026-0' + (7 - i) + '-01T00:00',
    deposit: i === 1 ? 100 : 50, capital: 500, leverage: 5, reinvest: 50,
    gain: 10, loss: 10, sensitivity: 20,
  }));
}

// Uniform wall-clock minutes in MSK, independent of the browser's time zone.
function calendarMonths(start, end) {
  const month = (date) => {
    const [year, index, day, hour, minute] = date.split(/[-T:]/).map(Number);
    const leap = year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0);
    const days = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31][index - 1];
    return { index: year * 12 + index, minutes: ((day - 1) * 24 + hour) * 60 + minute, size: days * 1440 };
  };
  const from = month(start);
  const to = month(end);
  if (from.index === to.index) return (to.minutes - from.minutes) / from.size;
  return to.index - from.index - 1 + (from.size - from.minutes) / from.size + to.minutes / to.size;
}

function demoCandidates(pkg) {
  const strategies = [];
  const months = calendarMonths(pkg.start, pkg.end);
  const deposit = Number(pkg.deposit);
  // The fictional contract history includes selection. Only some samples have later data.
  const year = Number(pkg.start.slice(0, 4));
  const start = year > 2 ? String(year - 2).padStart(4, '0') + '-07-01T00:00' : '0001-01-01T00:00';
  const end = pkg.end < '2026-08-01T00:00' ? '2026-08-01T00:00' : pkg.end;
  const candidates = [
    [[12, 8], [15, 8.5], [10, 10], [11, 10]],
    [[15, 8.1], [11, 9], [10, 9.5], [9.999, 9]],
    [[12, 8.2], [11, 9.2], [10, 10], [13, 10.001]],
    [[13, 8.3], [11, 9.3], [10, 10], [12, 11]],
  ];
  if (pkg.id === '702') candidates[0][0] = [12, 5];
  candidates.forEach((variants, group) => {
    const agent = String(101 + group);
    const selected = variants.map(([monthly, mpu], index) => ({ monthly, mpu, index }))
      .filter(({ monthly, mpu }) => monthly >= pkg.gain && mpu <= pkg.loss)
      .sort((a, b) => a.mpu - b.mpu).slice(0, 3);
    for (const { monthly, mpu, index } of selected) {
      const version = index + 1;
      const i = group * 4 + index;
      const id = agent + '-' + version;
      const tf = [15, 30, 60, 120][index];
      const groups = [[{ operator: pkg.side === 'LONG' ? 'gt' : 'lt',
        left: {name: 'Candle', source: 'CLOSE', tf}, right: {name: 'Candle', source: 'OPEN', tf} }]];
      const entry = { id: 'demo-entry', groups, tf, rationale: 'Условный пример по цвету свечи' };
      const grid = { mode: ['SIMPLE', 'CUSTOM', 'SIGNAL'][index % 3],
        offsets: [0, (i+1)/100], weights: [1, 1], add_groups: version === 3 ? groups : [], add_tf: tf };
      const exit = { id: 'demo-exit', kind: 'fixed', pnl: 0.01, stop: null, stop_groups: [], groups: [] };
      const engine = { mode: grid.mode, offsets: grid.offsets, weights: grid.weights,
        exit: exit.kind, pnl: exit.pnl, stop: exit.stop, deposit_usdt: deposit };
      const strategy = { evaluation_schedule: 'union_closes', entry_groups: groups, add_groups: grid.add_groups };

      const run = { schema_version: 1, engine, strategy, conditions: { profile: 'Синтетический пример' } };
      const metrics = (rate, risk, duration, trades, remainder, fees) => ({
        monthly: rate, mpu: risk, net: deposit * rate / 100 * duration,
        floatingLoss: deposit * risk / 100, trades, remainder, fees,
      });
      const local = metrics(monthly, mpu, months, 14 + i, i % 2 ? null : -deposit * 0.012, 0.36);
      const historyEnd = i % 2 ? end : pkg.end;
      const history = metrics(8, 14, calendarMonths(start, historyEnd), 286 + i, null, 8.24);
      strategies.push({ id, agent, version, packageId: pkg.id, demo: true,
        title: 'Свеча ' + tf + ' мин · пример ' + (i + 1), mode: ['Простой', 'Свой', 'Сигнал'][index % 3],
        config: { entry, grid, exit }, local: { ...local, run }, history: { ...history, start, end: historyEnd },
        later: i % 2 && end > pkg.end ? { start: pkg.end, end, monthly: 9, mpu: 7 } : null,
        drop: monthly === 15 ? (i % 2 ? 4 / 15 * 100 : 20) : 16,
      });
    }
  });
  return strategies;
}
