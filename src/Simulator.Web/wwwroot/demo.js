// Deterministic UI fixtures. No imported strategies or backtest results.
function createDemo() {
  const packages = ['SOLUSDT', 'XRPUSDT', 'SOLUSDT'].map((symbol, i) => ({
    id: String(701 + i), status: 'ready', symbol, side: i === 1 ? 'SHORT' : 'LONG',
    start: '2024-0' + (i+1) + '-01T00:00', end: '2024-0' + (i+2) + '-01T00:00',
  }));
  const strategies = [];
  const veles = {};
  for (const pkg of packages) {
    for (let i = 0; i < (pkg === packages[0] ? 12 : 3); i++) {
      const agent = String(101 + Math.floor(i / 3));
      const version = 1 + i % 3;
      const id = agent + '-' + version;
      const tf = [15, 30, 60][version - 1];
      const groups = [[{ operator: pkg.side === 'LONG' ? 'gt' : 'lt',
        left: {name: 'Candle', source: 'CLOSE', tf}, right: {name: 'Candle', source: 'OPEN', tf} }]];
      const entry = { id: 'demo-entry', groups, tf, rationale: 'Условный пример по цвету свечи' };
      const grid = { mode: ['SIMPLE', 'CUSTOM', 'SIGNAL'][version-1],
        offsets: [0, (i+1)/100], weights: [1, 1], add_groups: version === 3 ? groups : [], add_tf: tf };
      const exit = { id: 'demo-exit', kind: 'fixed', pnl: 0.01, stop: null, stop_groups: [], groups: [] };
      const engine = { mode: grid.mode, offsets: grid.offsets, weights: grid.weights,
        exit: exit.kind, pnl: exit.pnl, stop: exit.stop, deposit_usdt: 50 };
      const strategy = { evaluation_schedule: 'union_closes', entry_groups: groups, add_groups: grid.add_groups };
      const metrics = { trades: 10 + i, net: (i - 5) * 0.75, dd: (i + 1) / 4 };
      const run = { schema_version: 1, engine, strategy, conditions: { profile: 'Синтетический пример' } };
      strategies.push({ id, agent, version, packageId: pkg.id, demo: true,
        title: 'Свеча ' + tf + ' мин · пример ' + (i+1), mode: ['Простой','Свой','Сигнал'][version-1],
        config: { entry, grid, exit }, local: { ...metrics, run } });
      if (i < 2) {
        const period = {start_ms: Date.parse(pkg.start + '+03:00'), end_ms: Date.parse(pkg.end + '+03:00')};
        veles[pkg.id + '-' + id] = { ...metrics, net: metrics.net + i / 2, deposit_usdt: 50,
          market: { pair: pkg.symbol, side: pkg.side }, replay: { period, engine, strategy } };
      }
    }
  }
  return { packages, strategies, veles, initialVerification: ['701-101-1'] };
}
