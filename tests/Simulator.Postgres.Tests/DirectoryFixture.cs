using Xunit;

[assembly: AssemblyFixture(typeof(Simulator.Postgres.Tests.DirectoryFixture))]

namespace Simulator.Postgres.Tests;

// xUnit владеет только родительским каталогом. Каждый сценарий получает
// свои файлы, в том числе при параллельном запуске и повторах теории.
public sealed class DirectoryFixture : IDisposable
{
    internal const string CasePrefix = "research-fixture-";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("research-tests-");

    internal static async ValueTask<SyntheticDirectory> CreateCaseAsync()
    {
        var fixture = await TestContext.Current.GetFixture(typeof(DirectoryFixture)) as DirectoryFixture
            ?? throw new InvalidOperationException("Missing xUnit directory fixture.");
        return new SyntheticDirectory(fixture.root.CreateSubdirectory(CasePrefix + Guid.NewGuid().ToString("N")));
    }

    public void Dispose() => root.Delete(true);
}
