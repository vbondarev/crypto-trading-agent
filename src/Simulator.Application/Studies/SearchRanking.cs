namespace Simulator.Application.Studies;

internal static class SearchRanking
{
    internal static RankedResult[] Rank(Conditions form, IEnumerable<SearchResult> results)
    {
        var ordered = results.DistinctBy(r => r.Attempt).Where(r => r.Failure(form) == null)
            .OrderByDescending(r => r.Net).ThenBy(r => r.Attempt)
            .GroupBy(r => r.Agent).SelectMany(g => g.Take(3))
            .OrderByDescending(r => r.Net).ThenBy(r => r.Attempt).ToArray();
        var rank = 0;
        var rows = new RankedResult[ordered.Length];
        for (var i = 0; i < ordered.Length; i++)
        {
            if (i == 0 || ordered[i - 1].Net != ordered[i].Net)
            {
                rank = i + 1;
            }
            rows[i] = new(rank, ordered[i]);
        }
        return rows;
    }
}
