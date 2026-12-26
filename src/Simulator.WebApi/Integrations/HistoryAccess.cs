using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryAccess(CandleReader history, IHistoryPages journal,
    IBybitMinutes market, HistoryLoader loader, IResearchJournal store, HistoryQueries? coordination = null)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> queries = coordination ?? new HistoryQueries();

    public async Task<IResult> Query(Research run, JsonElement call, JsonElement args, CancellationToken token)
    {
        // Одновременно расширяем историю только один раз для конкретного запуска.
        // Другие запуски и отмена не ждут завершения чужого запроса.
        var current = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        while (queries.GetOrAdd(run.Id, current) is { } previous && previous != current)
        {
            await previous.Task.WaitAsync(token);
        }

        try
        {
            var text = await Resolve(run, args, token);
            await EnsureActive(run, token);
            return Results.Json(new
            {
                jsonrpc = ResearchContract.JsonRpc, id = call,
                result = new { content = new[] { new { type = "text", text } } },
            });
        }
        catch (Exception ex) when (!token.IsCancellationRequested && (SharedPage.SourceFailure(ex) || ex is ArgumentException))
        {
            return Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call, error = new { code = -32602, message = "History unavailable" } });
        }
        finally
        {
            queries.TryRemove(run.Id, out _);
            current.SetResult();
        }
    }

    private async Task EnsureActive(Research expected, CancellationToken token)
    {
        if (await store.Read(expected.Id, token) is not { Active: true, Cancelling: false, ContextRead: true } actual ||
            actual.Session != expected.Session || actual.Generation != expected.Generation || actual.DataVersion != expected.DataVersion)
        {
            throw new InvalidDataException();
        }
    }

    private async Task<string> Resolve(Research run, JsonElement args, CancellationToken token)
    {
        await EnsureActive(run, token);
        if (args.EnumerateObject().Any(x => x.Name is not ("symbol" or "scale" or "from" or "to" or "decision" or "cursor")))
        {
            throw new InvalidDataException();
        }

        string? Value(string key) => args.TryGetProperty(key, out var item) ? item.GetString() : null;
        long? Time(string key) => Value(key) is { } time
            ? DateTimeOffset.ParseExact(time, ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
                CultureInfo.InvariantCulture, DateTimeStyles.None).ToUnixTimeMilliseconds() : null;
        var symbol = Value("symbol") ?? run.Conditions.Symbol;
        var scale = Value("scale") switch
        {
            null or "month" => 0L, "M1" => 60000L, "H1" => 3600000L, "D1" => 86400000L, _ => throw new InvalidDataException(),
        };
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var decision = Time("decision");
        var cursor = Value("cursor");
        var from = Time("from");
        var to = Time("to") ?? end;
        if (!run.Instruments().Contains(symbol) || from >= to || to > end || decision > end ||
            from is < 0 || from % 60000 is > 0 || to % 60000 != 0 || cursor == "")
        {
            throw new InvalidDataException();
        }

        var filter = ResearchProtocol.Hash(JsonSerializer.Serialize(new { run.DataVersion, symbol, from, to, decision, scale }));
        if (await journal.Page(run.Id, filter, cursor, token: token) is { } saved)
        {
            return saved;
        }

        if (cursor != null)
        {
            var previous = await journal.Page(run.Id, filter, cursor, true, token) ?? throw new InvalidDataException();
            from = JsonSerializer.Deserialize<JsonElement>(previous).GetProperty("until").GetInt64();
        }

        if (!from.HasValue || from < start)
        {
            var listing = await market.Listing(symbol, token);
            from ??= (listing + 59999) / 60000 * 60000;
            if (from < listing || from >= to)
            {
                throw new InvalidDataException();
            }
        }

        var begin = from.Value;
        if (decision is { } at)
        {
            to = Math.Min(to, at / 60000 * 60000);
            if (begin >= to)
            {
                throw new InvalidDataException();
            }
        }

        var until = scale == 0 ? to : Math.Min(to, begin / scale * scale + 250 * scale);
        var early = Math.Min(start, until);
        var parts = await journal.Parts(run.Id, symbol, begin, early, token);
        foreach (var part in parts.Where(p => p.Revision == null))
        {
            await Supplement(run, symbol, part.From, part.To, token);
        }

        var segments = await journal.Parts(run.Id, symbol, begin, early, token);
        if (until > start)
        {
            segments.Add((Math.Max(start, begin), until, long.Parse(run.DataVersion!.Split('-')[0], CultureInfo.InvariantCulture)));
        }

        var rows = segments.ToAsyncEnumerable().SelectMany(p => history.Read(symbol, p.From, p.To, p.Revision!.Value, token, end, decision));
        var selected = CandleAggregator.Aggregate(rows, Math.Max(scale, 60000), decision, token);
        var months = new SortedDictionary<string, long>();
        var bars = new List<Minute>();
        var gaps = new List<long[]>();
        var position = begin;
        long? first = null;
        long? last = null;
        await foreach (var bar in selected)
        {
            first ??= bar.Opened;
            last = bar.Closed;
            if (bar.Opened > position)
            {
                gaps.Add([position, bar.Opened]);
            }

            position = bar.Closed;
            if (scale == 0)
            {
                var month = DateTimeOffset.FromUnixTimeMilliseconds(bar.Opened).ToOffset(TimeSpan.FromHours(3))
                    .ToString("yyyy-MM", CultureInfo.InvariantCulture);
                months[month] = months.GetValueOrDefault(month) + 1;
            }
            else
            {
                bars.Add(bar);
            }
        }

        if (position < until)
        {
            gaps.Add([position, until]);
        }

        var text = JsonSerializer.Serialize(new
        {
            symbol, run.DataVersion, begin, until, first, last, months, bars, gaps, decision,
            warning = gaps.Count > 0 ? "Неполное покрытие или недоступные интервалы" : null,
            next = until < to ? Guid.NewGuid().ToString("N") : null,
        }, ResearchProtocol.Json);
        await EnsureActive(run, token);
        await journal.RecordPage(run.Id, filter, cursor, text, run, token);
        return text;
    }

    private async Task Supplement(Research run, string symbol, long from, long to, CancellationToken token)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var pages = loader.CreatePages();
            var gaps = await CandleCoverage.Gaps(history.Read(symbol, from, to, long.MaxValue, token), from, to, token).ToListAsync(token);
            foreach (var gap in gaps)
            {
                for (var at = gap.From; at < gap.To; at += 60000000)
                {
                    await EnsureActive(run, token);
                    if (loader.Space((gap.To - at) / 60000) != null)
                    {
                        throw new InvalidDataException();
                    }

                    await pages.Read(symbol, 1, at, Math.Min(at + 60000000, gap.To), to, token, run: run);
                }
            }
        }

        var version = await history.Revision(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await foreach (var bar in history.Read(symbol, from, to, version, token, run.Conditions.End.ToUnixTimeMilliseconds()))
        {
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(bar, ResearchProtocol.Json));
        }

        await journal.Pin(run.Id, symbol, from, to, version, Convert.ToHexString(hash.GetHashAndReset()), token, run);
    }
}
