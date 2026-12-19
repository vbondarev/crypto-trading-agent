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
        Research Advance(long? next, bool gap)
        {
            var missing = gap ? cursor.Gaps.Append(symbol).Distinct().ToArray() : cursor.Gaps;
            return run with
            {
                Action = $"Ранний контекст · {symbol}",
                MarketCursor = new(cursor.Index + (next == null ? 1 : 0), next, missing, 0),
            };
        }

        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            return Advance(null, true);
        }
        try
        {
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
