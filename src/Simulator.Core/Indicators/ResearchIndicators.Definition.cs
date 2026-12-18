namespace Simulator.Core.Indicators;

internal static partial class ResearchIndicators
{
    internal sealed record Definition(Func<Input, ResearchIndicator, double?[]> Calculate,
        (string Name, object? Default)[] Parameters)
    {
        internal int IndexOf(string name) => Array.FindIndex(Parameters, parameter => parameter.Name == name);
    }
}
