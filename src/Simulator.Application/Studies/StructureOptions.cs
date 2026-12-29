using System.Text.Json;

namespace Simulator.Application.Studies;

internal sealed class StructureOptions
{
    public ComparisonPolicy Comparison { get; set; } = new();
    public InferenceOptions Inference { get; set; } = new();
    public string[] Scales { get; set; } = [];
    public int Window { get; set; }
    public int Period { get; set; }
    public decimal Multiplier { get; set; }
    public decimal[] Reversals { get; set; } = [];
    public decimal[] PercentZones { get; set; } = [];
    public decimal[] AtrZones { get; set; } = [];

    public decimal[] Depths { get; set; } = [];
    public int[] Horizons { get; set; } = [];
    public decimal[] BounceDistances { get; set; } = [];
    public decimal[] Continuations { get; set; } = [];
    public Cost[] Costs { get; set; } = [];

    internal sealed record Cost(decimal Miss, decimal FalseSignal);

    internal static readonly decimal[] TurnGrid = [0.5m, 1, 2, 3, 5];

    internal StructureOptions WithWidth(int width)
    {
        var copy = (StructureOptions)MemberwiseClone();
        copy.Window = width;
        return copy;
    }

    internal bool Valid => Inference is { Valid: true } && Comparison is { RegimeBars: >= 3, MarketBars: >= 3 } && Window is 3 or 5 or 7 && Period > 0 && Multiplier > 0 &&
        Scales.Length > 0 && Scales.Distinct().Count() == Scales.Length &&
        Scales.All(s => s is "D1" or "H4" or "H1" or "M15") &&
        Positive(Reversals) && Positive(PercentZones) && Positive(AtrZones) &&
        Positive(Depths) && Positive(BounceDistances) && Positive(Continuations) &&
        Horizons.Length > 0 && Horizons.All(h => h > 0) && Horizons.Distinct().Count() == Horizons.Length &&
        Costs.Length > 0 && Costs.All(c => c is { Miss: > 0, FalseSignal: > 0 }) && Costs.Distinct().Count() == Costs.Length;

    internal string Fingerprint => ResearchProtocol.Hash(JsonSerializer.Serialize(this, ResearchProtocol.Json));

    private static bool Positive(decimal[] values) =>
        values.Length > 0 && values.All(v => v > 0) && values.Distinct().Count() == values.Length;
}
