using System.Numerics;

namespace Simulator.Application.Studies;

internal static class BlockInference
{
    internal sealed record Block(long Start, long End, int[] Groups);
    internal sealed record Interval(decimal Low, decimal High);
    internal sealed record Estimate(long Length, int Count, Interval? Effect, Interval? Loss, string? Reason);
    internal readonly record struct Contribution(decimal Effect, int Lost, int Useful);

    // Интервалы полуоткрытые. Пустые блоки тоже участвуют в повторном выборе.
    internal static Block[] Partition(long start, long end, long length, IEnumerable<(int Id, long Start, long End)> groups)
    {
        if (length <= 0 || end <= start || (end - start - 1) / length >= 100000)
        {
            return [];
        }
        var spans = groups.Where(g => g.End > start && g.Start < end).GroupBy(g => g.Id)
            .Select(g => (Id: g.Key, First: Math.Max(start, g.Min(x => x.Start)), Last: Math.Min(end, g.Max(x => x.End))))
            .OrderBy(x => x.First).ThenBy(x => x.Id).ToArray();
        var result = new List<Block>();
        var next = 0;
        for (var from = start; from < end;)
        {
            var until = Math.Min(end, from + length);
            var ids = new List<int>();
            while (next < spans.Length && spans[next].First < until)
            {
                var group = spans[next++];
                ids.Add(group.Id);
                if (group.Last > until)
                {
                    until = Math.Min(end, start + ((group.Last - start - 1) / length + 1) * length);
                }
            }
            result.Add(new(from, until, [.. ids]));
            from = until;
        }
        return [.. result];
    }

    internal static (int Low, int High)? Ranks(int m, int repeats)
    {
        if (m <= 0 || repeats < 4000L * m)
        {
            return null;
        }
        var divisor = 40L * m;
        return ((int)((repeats + divisor - 1) / divisor), repeats - (int)(repeats / divisor));
    }

    // Одинаковое начальное состояние для всех контрастов на одной сетке и в одной серии.
    private static int Next(ref ulong state, int count)
    {
        unchecked
        {
            var x = state += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return (int)(((UInt128)(x ^ (x >> 31)) * (uint)count) >> 64);
        }
    }

    internal static Estimate Calculate(long length, Block[] blocks, Dictionary<int, Contribution> values,
        InferenceOptions options, int m, bool checkLoss, CancellationToken token)
    {
        var data = blocks.Select(block =>
        {
            var list = block.Groups.Where(values.ContainsKey).Select(g => values[g]).ToArray();
            return (Sum: list.Sum(v => v.Effect), N: list.Length, Lost: list.Sum(v => v.Lost), Useful: list.Sum(v => v.Useful));
        }).ToArray();
        var count = data.Count(b => b.N > 0);
        Estimate Reject(string reason) => new(length, count, null, null, reason);
        if (count < Math.Max(2, options.MinBlocks))
        {
            return Reject("Мало информативных блоков");
        }
        var b = options.Repeats;
        if (Ranks(m, b) is not { } ranks || b > 10000000 || 2L * b * blocks.Length > options.Budget)
        {
            return Reject($"Недостаточен бюджет · нужно от {4000L * m} повторов, задано {b}");
        }
        // Разность потерь в [-1, 1]. Переводим каждый вклад в целое без потери
        // знаков до сложения. При разных размерах блоков округление суммы decimal
        // иначе создаёт фиктивный разброс даже у постоянного эффекта 1/3.
        BigInteger Units(Block block) => block.Groups.Where(values.ContainsKey)
            .Aggregate(BigInteger.Zero, (sum, id) => sum + new BigInteger(values[id].Effect * 1e28m));
        var reference = Array.FindIndex(data, x => x.N != 0);
        var units = Units(blocks[reference]);
        if (!Enumerable.Range(reference + 1, data.Length - reference - 1).Any(i =>
            data[i].N > 0 && Units(blocks[i]) * data[reference].N != units * data[i].N))
        {
            return Reject("Вырожденное распределение");
        }
        var effects = new decimal[b];
        var losses = checkLoss ? new decimal[b] : [];
        Interval? first = null;
        Interval? limit = null;
        bool Stable(Interval a, Interval v) => Math.Max(Math.Abs(a.Low - v.Low), Math.Abs(a.High - v.High)) <= options.Tolerance;
        Interval? Bounds(decimal[] sorted)
        {
            Array.Sort(sorted);
            return sorted[^1] == sorted[0] ? null : new(sorted[ranks.Low - 1], sorted[ranks.High - 1]);
        }
        for (var pass = 0; pass < 2; pass++)
        {
            var state = unchecked((ulong)(options.Seed + pass));
            for (var i = 0; i < b; i++)
            {
                if ((i & 255) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                var sum = 0m;
                var n = 0;
                var lost = 0;
                var useful = 0;
                for (var k = 0; k < data.Length; k++)
                {
                    var sample = data[Next(ref state, data.Length)];
                    sum += sample.Sum;
                    n += sample.N;
                    lost += sample.Lost;
                    useful += sample.Useful;
                }
                if (n == 0 || checkLoss && useful == 0)
                {
                    return Reject("Повтор без знаменателя");
                }
                effects[i] = sum / n;
                if (checkLoss)
                {
                    losses[i] = (decimal)lost / useful;
                }
            }
            var effect = Bounds(effects);
            var loss = checkLoss ? Bounds(losses) : null;
            if (effect == null || checkLoss && loss == null)
            {
                return Reject("Вырожденное распределение");
            }
            if (pass == 0)
            {
                first = effect;
                limit = loss;
            }
            else if (!Stable(first!, effect) || checkLoss && !Stable(limit!, loss!))
            {
                return Reject("Нестабильные границы двух серий");
            }
        }
        return new(length, count, first, limit, first!.High - first.Low > options.MaxWidth ||
            limit != null && limit.High - limit.Low > options.MaxWidth ? "Слишком широкий интервал" : null);
    }

    // Односторонняя граница Клоппера — Пирсона через инверсию биномиальной функции распределения.
    internal static double Upper(int errors, int trials)
    {
        if (errors < 0 || errors > trials)
        {
            throw new ArgumentOutOfRangeException(nameof(errors));
        }
        if (errors == trials)
        {
            return 1;
        }
        var lower = 0d;
        var upper = 1d;
        for (var step = 0; step < 60; step++)
        {
            var p = (upper + lower) / 2;
            var logTerm = trials * Math.Log(1 - p);
            var sum = Math.Exp(logTerm);
            for (var j = 1; j <= errors; j++)
            {
                logTerm += Math.Log((trials - j + 1d) / j * p / (1 - p));
                sum += Math.Exp(logTerm);
            }
            if (sum > 0.05)
            {
                lower = p;
            }
            else
            {
                upper = p;
            }
        }
        return upper;
    }

    internal static bool Qualified(int trials, int complete, int errors, int covered) =>
        trials == 110 && complete >= 100 && complete <= trials && errors >= 0 && errors <= trials &&
        covered >= 0 && covered <= complete && Upper(errors, trials) <= 0.05 && Upper(complete - covered, complete) <= 0.05;
}
