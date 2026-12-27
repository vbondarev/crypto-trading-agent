using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

internal static class EventVersionExtensions
{
    internal static async Task<string[]> InsertEventVersionsAsync(this ResearchDb db, string[] events, CancellationToken token)
    {
        if (events.Length == 0)
        {
            return [];
        }

        // В Evidence важны порядок и повторы, даже если версия уже есть в БД.
        var versions = new string[events.Length];
        for (var i = 0; i < events.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            versions[i] = Hash(events[i]);
        }

        // Проверка ключей до вставки оставила бы гонку с писателем вне журнала.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO event_versions (id, body)
            SELECT id, body FROM unnest({versions}::text[], {events}::text[]) AS batch(id, body)
            ON CONFLICT DO NOTHING
            """, token);
        return versions;
    }
}
