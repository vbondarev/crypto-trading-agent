using System.Globalization;

namespace Simulator.Application.Studies;

internal sealed record VelesLimit(string Field, string Unit, bool Integer = false, decimal? Minimum = null,
    decimal? Maximum = null, decimal? Step = null, decimal? Above = null, decimal? Below = null)
{
    internal static decimal Exact(double raw)
    {
        if (!double.IsFinite(raw) || !decimal.TryParse(raw.ToString("R", CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidDataException("Некорректное числовое значение параметра.");
        }
        if ((double)value != raw)
        {
            throw new InvalidDataException("Некорректное числовое значение параметра.");
        }
        return value;
    }

    internal void Check(double raw)
    {
        var value = Exact(raw);
        if (Unit == "percent")
        {
            value *= 100;
        }
        else if (Unit != "count")
        {
            throw new InvalidDataException("Неизвестная единица параметра.");
        }
        if (value < Minimum || value > Maximum || value <= Above || value >= Below ||
            Integer && decimal.Truncate(value) != value || Step is { } size && (size <= 0 || value % size != 0))
        {
            throw new InvalidDataException("Параметр вне локальных границ.");
        }
    }
}
