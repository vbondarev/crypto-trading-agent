using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.BlockInference;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    [Fact]
    public void WholeGroupsAndTailBudget()
    {
        var grid = Partition(0, 40, 10, [(1, 8, 12), (2, 20, 23)]);
        Assert.Equal(3, grid.Length);
        Assert.Equal(20, grid[0].End);
        Assert.Empty(grid[2].Groups);
        Assert.Equal((100, 19900), Ranks(5, 20000));
        Assert.Null(Ranks(5, 19999));
        Assert.Null(Ranks(0, 0));
        Assert.Equal(0.0295130496, Upper(0, 100), 9);
        Assert.False(Qualified(110, 110, 20, 110));
        Assert.True(Upper(20, 100) > 0.05);
        Assert.True(Upper(20, 1000) < 0.05);
        Assert.True(Qualified(110, 100, 0, 100));
        Assert.False(Qualified(110, 99, 0, 99));
        Assert.False(Qualified(110, 110, 0, 100));
    }

    [Fact]
    public void BlockMeansIgnoreRoundingFromUnequalGroupCounts()
    {
        Block[] blocks = [new(0, 1, [0]), new(1, 2, [.. Enumerable.Range(1, 30)])];
        var settings = new InferenceOptions { MinBlocks = 2, Repeats = 20000, Seed = 257,
            Budget = 80000, Tolerance = 0, MaxWidth = 1 };
        var values = Enumerable.Range(0, 31).ToDictionary(i => i, _ => new Contribution(1m / 3m, 0, 0));
        Estimate Check() => Calculate(1, blocks, values, settings, 5, false, TestContext.Current.CancellationToken);
        Assert.Equal("Вырожденное распределение", Check().Reason);
        // Разные вклады с тем же точным средним во втором блоке.
        values[1] = new(0, 0, 0);
        values[2] = new(2 * (1m / 3m), 0, 0);
        Assert.Equal("Вырожденное распределение", Check().Reason);
        values[1] = new(0.03m, 0, 0);
        var different = Check();
        Assert.Null(different.Reason);
        Assert.Equal(1m / 3m, different.Effect!.Low);
        Assert.InRange(different.Effect.High, 0.33433m, 0.33434m);
    }

    [Fact]
    public void StrictEndpointsAndUnavailableDiagnostics()
    {
        static int Classify(decimal low, decimal high, bool missing = false, decimal last = 1) =>
            HypothesisReport.Decide([.. Enumerable.Repeat(new Estimate(1, 10, new(low, high), null, null), 3)],
                [Math.Sign(low), Math.Sign(low), Math.Sign(low), last], 0.01m, missing, true);
        Assert.Equal(0, Classify(0.015m, 0.025m));
        Assert.Equal(1, Classify(0.010m, 0.025m));
        Assert.Equal(1, Classify(0.015m, 0.025m, last: -1));
        Assert.Equal(2, Classify(-0.025m, -0.015m, last: -1));
        Assert.Equal(1, Classify(-0.025m, -0.01m, last: -1));
        Assert.Equal(3, Classify(0.015m, 0.025m, true));
    }

    [Fact]
    public void CompleteSyntheticProfileProducesFourDistinctDecisions()
    {
        var policy = new InferenceOptions { MinBlocks = 8, Tolerance = 0.01m, MaxWidth = 0.08m,
            Repeats = 16000, Seed = 257, Budget = 50000000 };
        var spans = Enumerable.Range(0, 64).Select(i => (i, 4L * i, 4L * i + 1)).ToArray();
        var outcomes = new List<int>();
        foreach (var shift in new[] { 0.04m, 0.002m, -0.04m, 0m })
        {
            var values = spans.ToDictionary(t => t.i, t => new Contribution(shift + (t.i % 5 - 2) * 0.001m, 0, 0));
            var estimates = new[] { 4, 2, 8 }.Select(length =>
                Calculate(length, Partition(0, 256, length, shift == 0 ? [(0, 0L, 256L)] : spans),
                    values, policy, 4, false, TestContext.Current.CancellationToken)).ToArray();
            outcomes.Add(HypothesisReport.Decide(estimates, values.Values.Chunk(16).Select(g => g.Average(v => v.Effect)).ToArray(),
                0.01m, false, true));
        }
        Assert.Equal([0, 1, 2, 3], outcomes);
    }

    [Fact]
    public async Task CalibrateIndependentReports()
    {
        if (Environment.GetEnvironmentVariable("CALIBRATE_257") != "1")
        {
            return;
        }
        var token = TestContext.Current.CancellationToken;
        var random = new Random(257);
        var lines = new List<string>();
        var spans = Enumerable.Range(0, 128).SelectMany(i => new[] { (i, 4L * i, 4L * i + 1), (i, 4L * i, 4L * i + 1) }).ToArray();
        var grids = new[] { 4, 2, 8 }.Select(length => Partition(0, 512, length, spans)).ToArray();
        foreach (var (probability, truth) in new[] { (0.5, 0m), (0.6, 0.04m), (0.4, -0.04m) })
        {
            var samples = Enumerable.Range(0, 110).Select(_ => Enumerable.Range(0, 128)
                .ToDictionary(i => i, i => new Contribution(random.NextDouble() < probability ? 0.2m : -0.2m, 0, 0))).ToArray();
            foreach (var m in new[] { 1, 5 })
            {
                var policy = new InferenceOptions { MinBlocks = 16, Tolerance = 0.04m, MaxWidth = 0.2m,
                    Repeats = m * 4000, Seed = 257, Budget = 50000000 };
                var complete = 0;
                var covered = 0;
                var errors = 0;
                var correct = 0;
                var sensitive = 0;
                foreach (var sample in samples)
                {
                    var results = grids.Select(g => Calculate(g[0].End, g, sample, policy, m, false, token)).ToArray();
                    if (results.Any(r => r.Reason != null))
                    {
                        continue;
                    }
                    complete++;
                    var bounds = results[0].Effect!;
                    covered += bounds.Low <= truth && bounds.High >= truth ? 1 : 0;
                    var gains = sample.Values.Chunk(32).Select(part => part.Average(v => v.Effect)).ToArray();
                    var direction = HypothesisReport.Decide(results, gains, 0.01m, false, true);
                    sensitive += results.Any(r => (r.Effect!.Low > 0.01m) != (bounds.Low > 0.01m) ||
                        (r.Effect.High < -0.01m) != (bounds.High < -0.01m)) ? 1 : 0;
                    if (direction == 0 || direction == 2)
                    {
                        var right = direction == 0 ? truth > 0.01m : truth < -0.01m;
                        errors += right ? 0 : 1;
                        correct += right ? 1 : 0;
                    }
                }
                var pass = Qualified(110, complete, errors, covered);
                lines.Add(FormattableString.Invariant($"π={probability} m={m} complete={complete}/110 covered={covered} errors={errors} correct={correct} changed={sensitive} upper={Upper(errors,110):F6} lower={1-Upper(complete-covered,complete):F6} allowed={pass}"));
                Assert.Equal(complete >= 100 && Upper(errors, 110) <= 0.05 && 1 - Upper(complete - covered, complete) >= 0.95, pass);
            }
        }
        await File.WriteAllLinesAsync(Path.Combine(AppContext.BaseDirectory, "calibration-257.txt"), lines, token);
    }
}
