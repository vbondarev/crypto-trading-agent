using System.Collections.ObjectModel;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

/// <summary>Именованный неизменяемый набор параметров закрытого исследовательского индикатора.</summary>
public sealed class ResearchIndicator : IEquatable<ResearchIndicator>
{
    private readonly double?[] values;

    private ResearchIndicator(string name, double?[] values)
    {
        Name = name;
        this.values = values;
    }

    public string Name { get; }

    public static IReadOnlyList<string> Names => ResearchIndicators.Names;

    public IReadOnlyDictionary<string, double?> Parameters => new ReadOnlyDictionary<string, double?>(
        ResearchIndicators.GetDefinition(Name).Parameters.Select((parameter, index) => (parameter.Name, Value: values[index]))
            .ToDictionary(parameter => parameter.Name, parameter => parameter.Value, StringComparer.Ordinal));

    public static ResearchIndicator Create(string name, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var definition = ResearchIndicators.GetDefinition(name);
        if (parameters is not null)
        {
            foreach (var key in parameters.Keys)
            {
                if (definition.IndexOf(key) < 0)
                {
                    throw new ArgumentException($"Unknown {name} parameter: {key}", nameof(parameters));
                }
            }
        }

        var values = new double?[definition.Parameters.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var parameter = definition.Parameters[i];
            var supplied = parameters is not null && parameters.TryGetValue(parameter.Name, out var value)
                ? value : parameter.Default;
            values[i] = Validate(name, parameter.Name, supplied);
        }

        return new(name, values);
    }

    public bool Equals(ResearchIndicator? other) =>
        other is not null && Name == other.Name && values.AsSpan().SequenceEqual(other.values);

    public override bool Equals(object? obj) => obj is ResearchIndicator other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        foreach (var value in values)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    internal double? Value(string parameter) => values[ResearchIndicators.GetDefinition(Name).IndexOf(parameter)];
    internal int Length(string parameter) => (int)Value(parameter)!.Value;
    internal double Number(string parameter) => Value(parameter)!.Value;

    private static double? Validate(string name, string parameter, object? input)
    {
        const string Alma = "Arnaud Legoux Moving Average";
        const string LeastSquares = "Least Squares Moving Average";

        if (parameter == "atr_period" && input is null)
        {
            return null;
        }

        var number = input switch { int integer => integer, double real => real, _ => double.NaN };
        var valid = parameter switch
        {
            "offset" when name == Alma => number is >= 0 and <= 1,
            "offset" => input is int and >= 0,
            "k" or "sigma" or "inner_amp" => number > 0 && double.IsFinite(number),
            IndicatorKey.Period when name == LeastSquares => input is int and >= 2,
            _ => input is int and > 0,
        };
        return valid ? number : throw new ArgumentException($"Invalid {name} parameter: {parameter}", "parameters");
    }
}
