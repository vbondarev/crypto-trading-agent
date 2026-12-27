using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Simulator.Persistence.Database;

namespace Simulator.Postgres.Tests;

public sealed class ModelCatalogTests : TestDatabase
{
    protected override bool InitializeDirectory => false;

    [Fact]
    public async Task TechnicalReportRightsAreRequiredEvenWithMatchingMigrationHistory()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        // Проверяем права роли средствами PostgreSQL на изолированной тестовой схеме.
        await db.Database.ExecuteSqlRawAsync("REVOKE INSERT ON technical_results FROM research_app", token);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.CheckHistoryAsync(db, token));
        Assert.Contains("technical_results", failure.Message);
    }

    [Fact]
    public async Task NamedSetsCoverEveryTableForBothContextConstructors()
    {
        await using var direct = new ResearchDb(OwnerConnection);
        await using var scope = Stores().CreateScope();
        var scoped = scope.ServiceProvider.GetRequiredService<ResearchDb>();
        var sets = typeof(ResearchDb).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .ToDictionary(p => p.PropertyType.GenericTypeArguments[0]);
        Assert.Equal(30, sets.Count);
        var configurations = typeof(ResearchDb).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && !t.ContainsGenericParameters)
            .SelectMany(t => t.GetInterfaces().Where(i => i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>))
                .Select(i => i.GenericTypeArguments[0])).ToArray();
        Assert.Single(configurations, type => type == typeof(Simulator.Persistence.Entities.TechnicalEntity));
        Assert.Equal("technical_results", direct.Model.FindEntityType(typeof(Simulator.Persistence.Entities.TechnicalEntity))!.GetTableName());

        foreach (var db in new[] { direct, scoped })
        {
            var entities = db.Model.GetEntityTypes().ToArray();
            Assert.Equal(entities.Length, sets.Count);
            foreach (var entity in entities)
            {
                var property = sets[entity.ClrType];
                Assert.Equal(entity.GetTableName(), JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
                var set = Assert.IsAssignableFrom<IQueryable>(property.GetValue(db));
                Assert.Equal(entity.ClrType, set.ElementType);
            }
        }
    }

    [Fact]
    public async Task RelationalModelMatchesCleanPostgresCatalog()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var model = db.GetService<IDesignTimeModel>().Model;
        var tables = model.GetRelationalModel().Tables.ToArray();
        Assert.Equal(30, tables.Length);
        Assert.Equal(206, tables.Sum(t => t.Columns.Count()));
        Assert.Equal(12, tables.Count(t => t.IsExcludedFromMigrations));
        Assert.False(tables.Single(t => t.Name == "project_sources").IsExcludedFromMigrations);
        Assert.DoesNotContain(model.GetEntityTypes().SelectMany(e => e.GetProperties()), p => p.IsShadowProperty());

        // Сравниваем имена, порядок частей ключа, уникальность и условия индексов независимо от EF.
        var catalog = await db.Database.SqlQueryRaw<string>("""
            SELECT concat_ws('|',c.relname,'column',a.attname,format_type(a.atttypid,a.atttypmod),
                CASE WHEN a.attnotnull THEN 'required' ELSE 'nullable' END,
                coalesce(pg_get_expr(d.adbin,d.adrelid),'')) AS "Value"
            FROM pg_class c JOIN pg_attribute a ON c.oid=a.attrelid
            LEFT JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum
            WHERE c.relnamespace='public'::regnamespace AND c.relkind='r' AND a.attnum>0 AND NOT a.attisdropped
                AND c.relname<>'__EFMigrationsHistory'
            UNION ALL
            SELECT concat_ws('|',c.relname,k.contype,k.conname,
                (SELECT string_agg(a.attname,',' ORDER BY u.ord) FROM unnest(k.conkey) WITH ORDINALITY u(num,ord)
                    JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum=u.num),
                CASE WHEN k.contype='f' THEN concat_ws('|',k.confrelid::regclass,
                    (SELECT string_agg(a.attname,',' ORDER BY u.ord) FROM unnest(k.confkey) WITH ORDINALITY u(num,ord)
                        JOIN pg_attribute a ON a.attrelid=k.confrelid AND a.attnum=u.num),
                    CASE k.confdeltype WHEN 'c' THEN 'Cascade' WHEN 'a' THEN 'NoAction' ELSE k.confdeltype::text END) END)
            FROM pg_constraint k JOIN pg_class c ON c.oid=k.conrelid
            WHERE c.relnamespace='public'::regnamespace AND c.relname<>'__EFMigrationsHistory' AND k.contype IN ('p','f','u')
            UNION ALL
            SELECT concat_ws('|',c.relname,'index',i.relname,idx.indisunique::text,
                (SELECT string_agg(pg_get_indexdef(i.oid,n,true),',' ORDER BY n) FROM generate_series(1,idx.indnkeyatts) n),
                trim(both '()' from coalesce(pg_get_expr(idx.indpred,c.oid),'')))
            FROM pg_index idx JOIN pg_class c ON c.oid=idx.indrelid JOIN pg_class i ON i.oid=idx.indexrelid
            WHERE c.relnamespace='public'::regnamespace AND NOT EXISTS
                (SELECT FROM pg_constraint WHERE conindid=i.oid AND contype IN ('p','u','x'))
            UNION ALL
            SELECT concat_ws('|',conrelid::regclass,'check',conname)
            FROM pg_constraint WHERE connamespace='public'::regnamespace AND contype='c'
            """).ToListAsync(token);
        var expected = tables.SelectMany(Describe).ToArray();
        var missing = expected.Except(catalog).Select(x => $"Only EF: {x}");
        var extra = catalog.Except(expected).Select(x => $"Only PostgreSQL: {x}");
        var errors = missing.Concat(extra).Order(StringComparer.Ordinal).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors));

        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_constraint WHERE conname='coins_instrument_id_fkey'
                AND condeferrable AND condeferred)
            AND EXISTS (SELECT FROM pg_constraint WHERE conname='disjoint_ranges' AND contype='x'
                AND pg_get_constraintdef(oid) LIKE 'EXCLUDE USING gist%')
            AND (SELECT start_value FROM pg_sequences WHERE schemaname='public' AND sequencename='coins_id_seq')=101
            AND (SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND is_identity='YES')=5
            AS "Value"
            """).SingleAsync(token));
    }

    private static IEnumerable<string> Describe(ITable table)
    {
        static string Names(IEnumerable<IColumn> columns) => string.Join(',', columns.Select(c => c.Name));
        foreach (var column in table.Columns)
        {
            var value = column.DefaultValueSql ?? Convert.ToString(column.DefaultValue, CultureInfo.InvariantCulture);
            yield return $"{table.Name}|column|{column.Name}|{column.StoreType}|{(column.IsNullable ? "nullable" : "required")}|{value}";
        }
        foreach (var key in table.UniqueConstraints)
        {
            yield return $"{table.Name}|{(key == table.PrimaryKey ? "p" : "u")}|{key.Name}|{Names(key.Columns)}";
        }
        foreach (var fk in table.ForeignKeyConstraints)
        {
            yield return $"{table.Name}|f|{fk.Name}|{Names(fk.Columns)}|{fk.PrincipalTable.Name}|{Names(fk.PrincipalColumns)}|{fk.OnDeleteAction}";
        }
        foreach (var index in table.Indexes)
        {
            yield return $"{table.Name}|index|{index.Name}|{(index.IsUnique ? "true" : "false")}|{Names(index.Columns)}|{index.Filter}";
        }
        foreach (var check in table.CheckConstraints)
        {
            yield return $"{table.Name}|check|{check.Name}";
        }
    }
}
