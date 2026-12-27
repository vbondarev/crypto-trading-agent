using System.Text.Json;

namespace Simulator.Application.Studies;

internal sealed class StructureOptions
{
    public string[] Scales { get; set; } = [];
    public int Window { get; set; }
    public int Period { get; set; }
    public decimal Multiplier { get; set; }
    public decimal[] Reversals { get; set; } = [];
    public decimal[] PercentZones { get; set; } = [];
    public decimal[] AtrZones { get; set; } = [];

    internal bool Valid => Window is 3 or 5 or 7 && Period > 0 && Multiplier > 0 &&
        Scales.Length > 0 && Scales.Distinct().Count() == Scales.Length &&
        Scales.All(s => s is "D1" or "H4" or "H1" or "M15") &&
        Positive(Reversals) && Positive(PercentZones) && Positive(AtrZones);

    internal string Fingerprint => ResearchProtocol.Hash(JsonSerializer.Serialize(this, ResearchProtocol.Json));

    private static bool Positive(decimal[] values) =>
        values.Length > 0 && values.All(v => v > 0) && values.Distinct().Count() == values.Length;
}
