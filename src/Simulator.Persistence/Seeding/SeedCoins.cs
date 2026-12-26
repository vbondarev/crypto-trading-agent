using System.Buffers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;

namespace Simulator.Persistence.Seeding;

internal static class SeedCoins
{
    internal readonly record struct InstrumentKey(string Exchange, string Market, string Symbol);

    internal static async Task<JsonElement> ResolveAsync(ResearchDb db, JsonElement rows, CancellationToken token)
    {
        var keys = new HashSet<InstrumentKey>();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (Key(row) is { } key)
            {
                keys.Add(key);
            }
        }

        if (keys.Count == 0)
        {
            return Bind(rows, new Dictionary<InstrumentKey, long>(), token);
        }

        var exchanges = keys.Select(k => k.Exchange).Distinct().ToArray();
        var markets = keys.Select(k => k.Market).Distinct().ToArray();
        var symbols = keys.Select(k => k.Symbol).Distinct().ToArray();
        var instruments = await db.Instruments
            .Where(i => exchanges.Contains(i.Exchange) && markets.Contains(i.Market) && symbols.Contains(i.Symbol))
            .Select(i => new { i.Id, i.Exchange, i.Market, i.Symbol })
            .ToDictionaryAsync(i => new InstrumentKey(i.Exchange, i.Market, i.Symbol), i => i.Id, token);
        return Bind(rows, instruments, token);
    }

    private static InstrumentKey? Key(JsonElement row)
    {
        var instrument = row.GetProperty("instrument");
        return instrument.ValueKind == JsonValueKind.Null ? null : new InstrumentKey(
            instrument.GetProperty("exchange").GetString()!,
            instrument.GetProperty("market").GetString()!,
            instrument.GetProperty("symbol").GetString()!);
    }

    internal static JsonElement Bind(JsonElement rows, IReadOnlyDictionary<InstrumentKey, long> instruments,
        CancellationToken token)
    {
        var used = new HashSet<long>();
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            foreach (var property in row.EnumerateObject())
            {
                if (!property.NameEquals("instrument"))
                {
                    property.WriteTo(writer);
                }
            }
            if (Key(row) is { } key)
            {
                if (!instruments.TryGetValue(key, out var id) || !used.Add(id))
                {
                    throw new InvalidDataException("Unknown or duplicate coin instrument");
                }
                writer.WriteNumber("instrument_id", id);
            }
            else
            {
                writer.WriteNull("instrument_id");
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }
}
