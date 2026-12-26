using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Simulator.Postgres.Tests;

// Измеряем реальные команды только текущей временной БД, без параметров и текста SQL в отчёте.
internal sealed class CandleSqlTrace : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly List<IDisposable> subscriptions = [];
    private readonly string? database;
    internal int Total, Metadata, Fingerprints, Snapshots;
    internal double FingerprintMs;
    internal long CandleRows;

    internal CandleSqlTrace(string connection)
    {
        database = new NpgsqlConnectionStringBuilder(connection).Database;
        subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "Microsoft.EntityFrameworkCore")
        {
            subscriptions.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name ||
                name == RelationalEventId.DataReaderDisposing.Name));
        }
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Value is DataReaderDisposingEventData reader && reader.Command.Connection?.Database == database &&
            reader.Command.CommandText.Contains("candle_versions", StringComparison.Ordinal) &&
            reader.Command.CommandText.Contains(".volume", StringComparison.Ordinal) &&
            reader.Command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
        {
            // Полностью перечисленный поток заканчивается последним ReadAsync == false.
            CandleRows += reader.ReadCount - 1;
        }
        if (value.Value is not CommandExecutedEventData data || data.Command.Connection?.Database != database)
        {
            return;
        }
        var text = data.Command.CommandText;
        Total++;
        if (text.StartsWith("SELECT", StringComparison.Ordinal) && text.Contains("input_digest", StringComparison.Ordinal) &&
            text.Contains("input_bytes", StringComparison.Ordinal) && !text.Contains("input_body", StringComparison.Ordinal))
        {
            Fingerprints++;
            FingerprintMs += data.Duration.TotalMilliseconds;
        }
        else if (text.Contains("market_inputs", StringComparison.Ordinal) && text.StartsWith("SELECT", StringComparison.Ordinal))
        {
            Snapshots++;
        }
        else if (text.Contains("candle_versions", StringComparison.Ordinal) &&
            (text.Contains("max(", StringComparison.OrdinalIgnoreCase) || text.Contains("min(", StringComparison.OrdinalIgnoreCase)))
        {
            Metadata++;
        }
    }

    public void OnCompleted() { }
    public void OnError(Exception error) => throw error;
    public void Dispose()
    {
        foreach (var subscription in subscriptions)
        {
            subscription.Dispose();
        }
    }
}
