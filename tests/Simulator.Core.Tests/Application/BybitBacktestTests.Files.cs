using System.Globalization;
using System.Net;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Application.Bybit;
using Simulator.Application.Storage;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class BybitBacktestTests
{
    private sealed class Files : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("simulator-bybit-");

        internal Files()
        {
            var template = Path.Combine(Root, "template.json");
            File.WriteAllText(template, """
                {
                  "format": "simulator-dotnet-backtest",
                  "schema_version": 1,
                  "market": { "symbol": "OLDUSDT" },
                  "period": { "start_ms": 0, "end_ms": 60000 },
                  "data": { "instrument": { "path": "missing.json" } },
                  "options": { "budget": 100, "leverage": 1, "maker_fee": 0, "taker_fee": 0, "take_profit": 0.05 },
                  "strategy": {
                    "mode": "UnionCloses",
                    "entry": { "groups": [[{
                      "operator": "LessThan",
                      "left": { "spec": { "kind": "Candle", "interval_minutes": 1, "field": "Close" } },
                      "right": { "spec": { "kind": "Constant", "constant": 95 } }
                    }]] },
                    "exit": { "groups": [[{
                      "operator": "LessThan",
                      "left": { "spec": { "kind": "Candle", "interval_minutes": 1, "field": "Close" } },
                      "right": { "spec": { "kind": "Constant", "constant": 0 } }
                    }]] }
                  },
                  "service_fee_model": { "monthly_cap_usdt": 2, "positive_gross_share": 0.2 }
                }
                """);
            Request = new("SOLUSDT", Start, Start.AddMinutes(4), Start.AddMinutes(-1), template, Path.Combine(Root, "run"));
        }

        internal string Root => directory.FullName;
        internal BybitBacktestRequest Request { get; }
        public void Dispose() => directory.Delete(recursive: true);
    }
}
