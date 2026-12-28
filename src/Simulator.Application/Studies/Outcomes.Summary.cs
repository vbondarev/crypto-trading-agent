using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Cohort(string Rule, bool Up, decimal? Threshold, Distribution Distribution);
    internal sealed record Cell(string Rule, bool Up, int H, decimal A, bool? Returned, bool? Reached, int Count);
    internal sealed record Link(string Scale, string Kind, int Index, long Start, long End, int[] Legs, int Group);
    internal sealed record Result(Depth[] Depths, Bounce[] Bounces, Exit[] Exits, Cohort[] Rates, Cell[] Matrix, Contrast[] Comparisons);

    internal static Result Evaluate(Scale scale, StructureOptions options, Delisting? termination, CancellationToken token)
    {
        var series = new Series(scale, termination, token);
        var depths = series.Pullbacks(options.Depths).ToArray();
        var bounces = series.Bounces(options).ToArray();
        var exits = series.Breakouts(options).ToArray();
        var rules = scale.Zones.ToDictionary(z => z.Version, z => z.Rule);
        var rates = depths.GroupBy(d => (scale.Points[d.Pivot].Top, d.Threshold))
            .Select(g => new Cohort("depth", g.Key.Top, g.Key.Threshold, Describe(g.Select(d => d.Recovery), options.Horizons)))
            .Concat(exits.Where(x => x.Return != null).GroupBy(x => (Rule: rules[x.Edge], x.Up))
                .Select(g => new Cohort(g.Key.Rule, g.Key.Up, null, Describe(g.Select(x => x.Return!), options.Horizons))));
        var cells = from x in exits
                    from path in x.Paths
                    from goal in path.Targets
                    group x by new { Rule = rules[x.Edge], x.Up, path.H, goal.A, path.Returned, goal.Reached } into g
                    select new Cell(g.Key.Rule, g.Key.Up, g.Key.H, g.Key.A, g.Key.Returned, g.Key.Reached, g.Count());
        return new(depths, bounces, exits, [.. rates], [.. cells], [.. CompareBounces(bounces, scale, options)]);
    }

    internal static Link[] Connect(IEnumerable<(Scale Scale, Result Result)> inputs, CancellationToken token)
    {
        var rows = new List<Link>();
        var anchors = new List<(int Row, int Root)>();
        foreach (var (scale, result) in inputs)
        {
            void Add(string kind, int index, int i, int last)
            {
                var start = scale.Samples[i].Bar.Time;
                var end = scale.Samples[last].Bar.Closed;
                var legs = scale.Legs.Where(l => l.Start <= start && start < l.End).Select(l => l.Id).ToArray();
                rows.Add(new(scale.Name, kind, index, start, end, legs, rows.Count));
            }
            var pivots = new Dictionary<int, int>();
            for (var i = 0; i < result.Depths.Length; i++)
            {
                var pivot = result.Depths[i].Pivot;
                if (!pivots.TryAdd(pivot, rows.Count))
                {
                    anchors.Add((rows.Count, pivots[pivot]));
                }
                var watch = result.Depths[i].Recovery;
                Add("depth", i, watch.Start, watch.Last);
            }
            for (var i = 0; i < result.Bounces.Length; i++)
            {
                var b = result.Bounces[i];
                Add("bounce", i, b.Start, Math.Max(b.Last, b.Methods.Max(m => m.Signal?.Through ?? b.Last)));
            }
            for (var i = 0; i < result.Exits.Length; i++)
            {
                var x = result.Exits[i];
                Add("exit", i, x.Start, Math.Max(x.Return?.Last ?? x.Start, x.Paths.Select(p => p.Last).DefaultIfEmpty(x.Start).Max()));
            }
        }
        return Components(rows, anchors, token);
    }

    internal static Link[] Components(List<Link> rows, List<(int Row, int Root)> anchors, CancellationToken token)
    {
        var parent = Enumerable.Range(0, rows.Count).ToArray();
        int Root(int id)
        {
            while (parent[id] != id)
            {
                parent[id] = parent[parent[id]];
                id = parent[id];
            }
            return id;
        }
        var impulses = new Dictionary<int, int>();
        Link? longest = null;
        foreach (var row in rows.OrderBy(r => r.Start))
        {
            token.ThrowIfCancellationRequested();
            if (longest != null && row.Start < longest.End)
            {
                parent[row.Group] = Root(longest.Group);
            }
            if (longest == null || row.End > longest.End)
            {
                longest = row;
            }
            foreach (var leg in row.Legs)
            {
                if (!impulses.TryAdd(leg, row.Group))
                {
                    parent[Root(row.Group)] = Root(impulses[leg]);
                }
            }
        }
        foreach (var (row, root) in anchors)
        {
            parent[Root(row)] = Root(root);
        }
        return rows.Select(r => r with { Group = Root(r.Group) }).ToArray();
    }
}
