using System.Text.Json;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal sealed class InferenceOptions
{
    public long BlockMilliseconds { get; set; }
    public int MinBlocks { get; set; }
    public int Repeats { get; set; }
    public long Budget { get; set; }
    public int Seed { get; set; } = 257;
    public decimal MaxWidth { get; set; }
    public decimal Tolerance { get; set; }
    public decimal? LossLimit { get; set; }
    public int AgeBars { get; set; } = 50;
    public int Misses { get; set; } = 3;
    public decimal ControlMargin { get; set; } = 0.05m;
    public decimal ControlDistance { get; set; } = 0.002m;
    public decimal RsiLow { get; set; } = 30;
    public decimal RsiHigh { get; set; } = 70;
    public string Evidence { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Profile { get; set; } = "";
    public int CompleteReports { get; set; }
    public int FalseReports { get; set; } = -1;
    public int CoveredReports { get; set; } = -1;
    public bool StructuralBreak { get; set; }
    public bool DependenceVerified { get; set; }

    // Исключаем только сам ключ. Не меняем общие настройки во время проверки.
    internal static string ProfileKey(Research run, StructureOptions options, int m)
    {
        var settings = options.WithWidth(options.Window);
        settings.Inference = (InferenceOptions)options.Inference.MemberwiseClone();
        settings.Inference.Profile = "";
        return ResearchProtocol.Hash(JsonSerializer.Serialize(new
        {
            HypothesisCatalog.Version, ResearchContract.Source, run.ApiVersion, run.MethodologyVersion,
            run.InstructionVersion, run.DataVersion, run.Conditions, m, HypothesisReport.Result.Alpha, settings,
        }, ResearchProtocol.Json));
    }

    internal bool Valid => AgeBars > 0 && Misses > 0 && ControlDistance is > 0 and < 1 &&
        ControlMargin is >= 0 and <= 1 && RsiLow >= 0 && RsiLow < RsiHigh && RsiHigh <= 100;

    internal bool Complete => Valid && BlockMilliseconds is >= 2 and <= 315576000000 && MinBlocks >= 2 &&
        Repeats is > 0 and <= 10000000 && Budget > 0 && MaxWidth is > 0 and <= 2 && Tolerance > 0 &&
        !string.IsNullOrWhiteSpace(Evidence) && !string.IsNullOrWhiteSpace(Origin);
}
