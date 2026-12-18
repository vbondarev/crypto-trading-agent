using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public sealed record VelesComparisonOptions(string? Calculation = null, string? ExitKind = null, bool LimitEntry = false,
    VelesRounding BalanceRounding = VelesRounding.Auto, VelesRounding HeaderRounding = VelesRounding.Auto,
    VelesRounding MpuRounding = VelesRounding.Auto);
