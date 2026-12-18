using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulator.WebApi.Integrations;

internal sealed class HistoryAccess(History history, BybitMinutes market, HistoryLoader loader, ResearchStore store)
{
    private readonly SemaphoreSlim gate = new(1);

    public async Task<IResult> Query(Research run, JsonElement call, JsonElement args, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var text = await Resolve(run, args, token);
            EnsureActive(run);
            return Results.Json(new
            {
                jsonrpc = ResearchContract.JsonRpc, id = call,
                result = new { content = new[] { new { type = "text", text } } },
            });
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException or KeyNotFoundException
            or FormatException or HttpRequestException or ArgumentException or OverflowException)
        {
            return Results.Json(new { jsonrpc = ResearchContract.JsonRpc, id = call, error = new { code = -32602, message = "History unavailable" } });
        }
        finally
        {
            gate.Release();
        }
    }

    private void EnsureActive(Research expected)
    {
        if (store.Read(expected.Id) is not { Active: true, Cancelling: false, ContextRead: true } actual ||
            actual.Session != expected.Session || actual.Generation != expected.Generation || actual.DataVersion != expected.DataVersion)
        {
            throw new InvalidDataException();
        }
    }

    private async Task<string> Resolve(Research run, JsonElement args, CancellationToken token)
    {
        EnsureActive(run);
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

        var filter = ResearchStore.Hash(JsonSerializer.Serialize(new { run.DataVersion, symbol, from, to, decision, scale }));
        if (history.Page(run.Id, filter, cursor) is { } saved)
        {
            return saved;
        }

        if (cursor != null)
        {
            var previous = history.Page(run.Id, filter, cursor, true) ?? throw new InvalidDataException();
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
        var parts = history.Parts(run.Id, symbol, begin, early).ToList();
        foreach (var part in parts.Where(p => p.Revision == null))
        {
            await Supplement(run, symbol, part.From, part.To, token);
        }

        var segments = history.Parts(run.Id, symbol, begin, early).ToList();
        if (until > start)
        {
            segments.Add((Math.Max(start, begin), until, long.Parse(run.DataVersion!.Split('-')[0], CultureInfo.InvariantCulture)));
        }

        var rows = segments.SelectMany(p => history.Read(symbol, p.From, p.To, p.Revision!.Value, token, end, decision));
        var selected = History.Aggregate(rows, Math.Max(scale, 60000), decision);
        var months = new SortedDictionary<string, long>();
        var bars = new List<Minute>();
        var gaps = new List<long[]>();
        var position = begin;
        long? first = null;
        long? last = null;
        foreach (var bar in selected)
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
        }, ResearchStore.Json);
        EnsureActive(run);
        history.RecordPage(run.Id, filter, cursor, text);
        return text;
    }

    private async Task Supplement(Research run, string symbol, long from, long to, CancellationToken token)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var gaps = History.Gaps(history.Read(symbol, from, to, long.MaxValue, token), from, to).ToList();
            foreach (var gap in gaps)
            {
                for (var at = gap.From; at < gap.To; at += 60000000)
                {
                    EnsureActive(run);
                    if (loader.Space((gap.To - at) / 60000) != null)
                    {
                        throw new InvalidDataException();
                    }

                    await loader.Save(await market.Page(symbol, at, Math.Min(at + 60000000, gap.To), token), token);
                }
            }
        }

        var version = history.Revision();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var bar in history.Read(symbol, from, to, version, token, run.Conditions.End.ToUnixTimeMilliseconds()))
        {
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(bar, ResearchStore.Json));
        }

        history.Pin(run.Id, symbol, from, to, version, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
