namespace Simulator.WebApi.Integrations;

internal sealed class MarketSource(IBybitMinutes bybit, ResearchStore store, History history, HistoryLoader loader)
{
    // За шаг выполняем загрузку одной страницы, чтобы вовремя обработать отмену и восстановление.
    internal async Task<Research> Load(Research run, CancellationToken token, SharedPage? pages = null)
    {
        var cursor = run.MarketCursor ?? new MarketCursor(0, null, [], 0);
        var symbols = run.Instruments();
        if (cursor.Index == symbols.Length)
        {
            return run with { Session = Guid.NewGuid().ToString("N"), Action = null };
        }

        var symbol = symbols[cursor.Index];
        var end = run.Conditions.Start.ToUnixTimeMilliseconds();
        end -= end % MarketInput.Hour;
        var edges = MarketInput.Edges(run.Conditions.Start);
        var atEdge = cursor.Edge < edges.Length;
        Research Advance(long? next, bool gap)
        {
            var missing = gap ? cursor.Gaps.Append(symbol).Distinct().ToArray() : cursor.Gaps;
            return run with
            {
                Action = $"Ранний контекст · {symbol}",
                MarketCursor = atEdge
                    ? new(cursor.Index, cursor.Next, missing, 0, cursor.Edge + 1)
                    : new(cursor.Index + (next == null ? 1 : 0), next, missing, 0, next == null ? 0 : cursor.Edge),
            };
        }

        var requesting = false;
        try
        {
            if (!atEdge && cursor.Next == null)
            {
                requesting = true;
                var listing = await bybit.Listing(symbol, token);
                requesting = false;
                var first = (listing + MarketInput.Hour - 1) / MarketInput.Hour * MarketInput.Hour;
                return first >= end ? Advance(null, true) : Advance(first, false);
            }

            var from = atEdge ? edges[cursor.Edge].From : cursor.Next!.Value;
            var until = atEdge ? edges[cursor.Edge].To : Math.Min(end, from + 1000 * MarketInput.Hour);
            // Отрицательные ключи отделяют края минутных интервалов от времени страниц H1.
            var edge = atEdge ? -1L - cursor.Edge : from;
            var count = (until - from) / (atEdge ? 60000 : MarketInput.Hour);
            var saved = await store.Hours(run.Id, symbol, edge, token);
            if (saved == null)
            {
                if (loader.Space(count) is { } problem)
                {
                    return run.Finish(ResearchStatus.Error, problem);
                }

                requesting = true;
                await (pages ?? loader.CreatePages()).Read(symbol, atEdge ? 1 : 60, from, until, atEdge ? until : end, token, run: run);
                requesting = false;
                var revision = await history.Revision(token);
                var rows = await history.Read(symbol, from, until, revision, token,
                    run.Conditions.End.ToUnixTimeMilliseconds(), minutes: atEdge ? 1 : 60).ToArrayAsync(token);
                await store.PinHours(run.Id, symbol, edge, rows, token);
                // При гонке учитываем именно закреплённый набор, включая пустую страницу.
                saved = await store.Hours(run.Id, symbol, edge, token) ?? throw new InvalidDataException();
            }

            return Advance(atEdge || until == end ? null : until, saved.Length != count);
        }
        catch (Exception ex) when (requesting && !token.IsCancellationRequested && SharedPage.SourceFailure(ex))
        {
            return cursor.Attempt < 2
                ? run with { MarketCursor = cursor with { Attempt = cursor.Attempt + 1 } }
                : Advance(null, true);
        }
    }

    internal async Task<MarketInput[]> Inputs(Research run, CancellationToken token)
    {
        var inputs = new List<MarketInput>();
        foreach (var symbol in run.Instruments())
        {
            var earlier = await store.Earlier(run.Id, symbol, token);
            inputs.Add(await MarketInput.Read(history, run, symbol, earlier,
                run.MarketCursor?.Gaps.Contains(symbol) != false, token));
        }

        return inputs.ToArray();
    }
}
