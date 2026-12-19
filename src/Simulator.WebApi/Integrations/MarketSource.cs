namespace Simulator.WebApi.Integrations;

internal sealed class MarketSource(BybitMinutes bybit, ResearchStore store, History history, HistoryLoader loader)
{
    // One bounded request per worker step keeps cancellation and restart observable.
    internal async Task<Research> Load(Research run, CancellationToken token)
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

        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            return Advance(null, true);
        }
        try
        {
            if (atEdge)
            {
                var (left, right) = edges[cursor.Edge];
                var count = (right - left) / 60000;
                if (loader.Space(count) is { } issue)
                {
                    return run.Finish(ResearchStatus.Error, issue);
                }
                var minutes = await bybit.Page(symbol, left, right, token);
                // Negative slots keep minute edges separate from H1 page timestamps.
                store.PinHours(run.Id, symbol, -1L - cursor.Edge, minutes.ToArray());
                return Advance(null, minutes.Count != count);
            }
            if (cursor.Next is not { } from)
            {
                var listing = await bybit.Listing(symbol, token);
                var first = (listing + MarketInput.Hour - 1) / MarketInput.Hour * MarketInput.Hour;
                return first >= end ? Advance(null, true) : Advance(first, false);
            }
            var until = Math.Min(end, from + 1000 * MarketInput.Hour);
            if (loader.Space((until - from) / MarketInput.Hour) is { } problem)
            {
                return run.Finish(ResearchStatus.Error, problem);
            }
            var rows = await bybit.Page(symbol, from, until, token, minutes: 60);
            store.PinHours(run.Id, symbol, from, rows.ToArray());
            return Advance(until == end ? null : until, rows.Count != (until - from) / MarketInput.Hour);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or
            InvalidDataException or System.Text.Json.JsonException or TaskCanceledException or FormatException or KeyNotFoundException or InvalidOperationException or OverflowException)
        {
            return cursor.Attempt < 2
                ? run with { MarketCursor = cursor with { Attempt = cursor.Attempt + 1 } }
                : Advance(null, true);
        }
    }

    internal MarketInput[] Inputs(Research run, CancellationToken token) =>
        run.Instruments().Select(symbol => MarketInput.Read(history, run, symbol, store.Earlier(run.Id, symbol),
            run.MarketCursor?.Gaps.Contains(symbol) != false, token)).ToArray();
}
