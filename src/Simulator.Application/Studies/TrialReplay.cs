using Simulator.Application.Storage.CandleHistory;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Application.Studies;

internal sealed class TrialReplay(HistoricalData data, Scenario scenario, StructureOptions structure)
{
    internal sealed record Outcome(decimal Net, decimal Monthly, decimal Mpu, decimal Fees, decimal Funding,
        int Trades, decimal EquityDrawdown, decimal Floating, decimal OpenQuantity, RiskEvidence Risk, PeriodResult[] Months);

    internal static bool IncludesExit(long exit, DateTimeOffset until, DateTimeOffset end) =>
        exit < until.ToUnixTimeMilliseconds() || until == end && exit == end.ToUnixTimeMilliseconds();

    internal static decimal Realized(decimal closedBeforeFunding, decimal openFees, decimal signedFunding, decimal service) =>
        closedBeforeFunding - openFees + signedFunding - service;

    internal static IEnumerable<(DateTimeOffset Start, DateTimeOffset End, decimal Weight)> Months(DateTimeOffset start, DateTimeOffset end)
    {
        while (start < end)
        {
            var first = new DateTimeOffset(start.Year, start.Month, 1, 0, 0, 0, start.Offset);
            var next = first.AddMonths(1);
            var until = next < end ? next : end;
            yield return (start, until, (decimal)(until - start).Ticks / (next - first).Ticks);
            start = until;
        }
    }

    internal Outcome Run(Conditions form, StrategyTrial trial, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = form.Start.ToUnixTimeMilliseconds();
        var end = form.End.ToUnixTimeMilliseconds();
        var window = data.Window(start, end);
        if (window.Coverage.Status != "COMPLETE" || form.Start < scenario.From || form.End > scenario.Until)
        {
            throw new InvalidDataException("Недостаточно данных об издержках.");
        }
        var dataset = new ReplayDataset(data, start, end, symbol: form.Symbol);
        var schedule = dataset.Schedule(new(form.Symbol, start, end, trial.Options, trial.Signals));
        var input = trial.Trend == 0 ? schedule.PrepareReplay(dataset) :
            Filter(form, trial, window, schedule, start, end, token);
        var risk = new SelectionRisk(form, scenario, trial);
        var report = ReplayEngine.RunReport(input, new((double)scenario.ServiceCap, (double)scenario.ServiceShare),
            _ => token.ThrowIfCancellationRequested(), risk.Observe);
        var replay = report.Replay;
        var stats = report.Statistics;
        // Издержки исполнения уже в ценах. Чистый результат открытой позиции выводится отдельно.
        var net = Realized((decimal)stats.PlatformClosedNet, (decimal)stats.OpenDealFees,
            (decimal)replay.Funding, (decimal)stats.ServiceFee);
        var months = Months(form.Start, form.End).ToArray();
        var rows = new List<PeriodResult>();
        var trades = replay.Trades;
        var i = 0;
        var allocated = 0m;
        // Минуты ядра до сервисного сбора. Используем те же начисления, что и итог, без переноса
        // будущих расходов в прошлое. Месячный лимит сбрасывается в UTC, уплаченная сумма остаётся.
        var accruedService = 0m;
        var closed = 0;
        foreach (var minute in replay.Minutes)
        {
            token.ThrowIfCancellationRequested();
            while (closed < trades.Count && trades[closed].ExitMs <= minute.TimeMs)
            {
                accruedService += (decimal)report.Trades[closed++].ServiceFee;
            }
            risk.Mark(minute, accruedService);
        }
        foreach (var (from, until, _) in months)
        {
            var part = 0m;
            var firstTrade = i;
            var worst = 0m;
            while (i < trades.Count && IncludesExit(trades[i].ExitMs, until, form.End))
            {
                var t = trades[i++];
                worst = Math.Max(worst, (decimal)report.Trades[i - 1].TradeMpu);
                part += (decimal)(t.Net - t.Funding) - (decimal)report.Trades[i - 1].ServiceFee;
            }
            var flows = data.Funding.Keys.Where(t => t >= from.ToUnixTimeMilliseconds() && t < until.ToUnixTimeMilliseconds());
            foreach (var time in flows)
            {
                var index = (int)((time - start) / PreparedReplay.MinuteMs);
                part += (decimal)(replay.Minutes[index].Funding - (index == 0 ? 0 : replay.Minutes[index - 1].Funding));
            }
            // Открытые на границе сделки учитываются без нового запуска симулятора.
            var crossing = (i < trades.Count && trades[i].EntryMs < until.ToUnixTimeMilliseconds()) ||
                (firstTrade < trades.Count && trades[firstTrade].EntryMs < from.ToUnixTimeMilliseconds()) ||
                replay.Position?.EntryMs < until.ToUnixTimeMilliseconds();
            rows.Add(new(from, until, until == form.End ? net - allocated : part,
                Loss: crossing ? null : 100m * worst / form.Deposit, Trades: i - firstTrade));
            allocated += part;
        }
        return new(net, 100m * net / form.Deposit / months.Sum(m => m.Weight),
            100m * (decimal)stats.TradeMpu / form.Deposit, (decimal)(replay.Fees + stats.ServiceFee),
            (decimal)replay.Funding, trades.Count, risk.EquityDrawdown,
            (decimal)(replay.Position?.Net ?? 0), (decimal)(replay.Position?.Quantity ?? 0), risk.Evidence(trades.Count, (decimal)stats.MaxNotional), [.. rows]);
    }

    private PreparedReplay Filter(Conditions form, StrategyTrial trial, HistoryWindow window, ScheduledReplaySignals schedule,
        long start, long end, CancellationToken token)
    {
        var settings = structure.WithWidth(trial.Window);
        settings.Period = trial.Period;
        settings.Multiplier = trial.Multiplier;
        var scale = PriceStructure.Interval(trial.Scale);
        var minutes = window.Trade.Where(b => b.Prices.StartMs < end).Select(b =>
        {
            var c = b.Prices;
            var close = c.StartMs + PreparedReplay.MinuteMs;
            return new Minute(form.Symbol, c.StartMs, close, close, (decimal)c.Open, (decimal)c.High,
                (decimal)c.Low, (decimal)c.Close, (decimal)b.Volume, scenario.Revision);
        });
        var samples = PriceStructure.Calculate(trial.Scale, CandleAggregator.Aggregate(minutes, scale, null),
            window.Trade[0].Prices.StartMs, end, settings, 0, token).Samples;
        var i = -1;
        bool Match(long time)
        {
            while (i + 1 < samples.Length && samples[i + 1].Bar.Known <= time)
            {
                i++;
            }
            if (i < 0)
            {
                return false;
            }
            var direction = trial.Filter ? samples[i].Filtered : samples[i].Basic;
            return direction.High == trial.Trend && direction.Low == trial.Trend;
        }
        long[] Events(ReplaySignalStage stage) => schedule.Stages.TryGetValue(stage, out var s) ? [.. s.Events] : [];
        return new PreparedReplay(window.ExecutionTrade, window.ExecutionMark, start, end,
            Events(ReplaySignalStage.Entry).Where(Match).ToArray(), data.Instrument, trial.Options, data.Funding,
            new(Events(ReplaySignalStage.Add), Events(ReplaySignalStage.Exit), Events(ReplaySignalStage.Stop)));
    }
}
