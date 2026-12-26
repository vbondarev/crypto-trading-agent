using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage.News;

internal sealed class PinnedNews(string sources, string evidence, string report, string digest)
{
    internal string Sources { get; } = sources;
    internal string Evidence { get; } = evidence;
    internal string Digest { get; } = digest;
    internal bool IsIntact { get; } = ResearchProtocol.Hash(report) == digest;

    // MCP сначала проверяет аргументы и выбор источников. HTTP скрывает повреждённый отчёт за 404.
    internal string Report => IsIntact ? report : throw new InvalidDataException();

    internal NewsAnalysis.Report ReadReport() =>
        JsonSerializer.Deserialize<NewsAnalysis.Report>(Report, ResearchProtocol.Json)!;
}
