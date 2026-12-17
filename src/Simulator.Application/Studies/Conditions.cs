using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Simulator.Application.Studies;

internal sealed record Conditions(string Symbol, string Side, DateTimeOffset Start, DateTimeOffset End,
    decimal Deposit, decimal Capital, int Leverage, int Reinvest, decimal Gain, decimal Loss, decimal Sensitivity)
{
    public string Market => "Bybit linear USDT perpetual";
    public string Margin => ResearchContract.Margin;
    public string Profile => "Veles Полная свеча";
    public string Units => "deposit,capital: USDT; leverage: ×; reinvest: %; gain: % deposit/month; loss: % deposit; sensitivity: % relative";
    public string Interval => "[start,end) MSK";

    public static Conditions Parse(JsonElement body, Dictionary<string, string[]> errors)
    {
        string Read(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var item)
            ? item.ToString() : string.Empty;
        void Require(string name, bool valid, string message = "Проверьте значение поля.")
        {
            if (!valid)
            {
                errors[name] = [message];
            }
        }

        decimal Number(string name, decimal minimum = 0, decimal maximum = decimal.MaxValue, int? scale = null)
        {
            Require(name, decimal.TryParse(Read(name), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                && value >= minimum && value <= maximum && (scale is null || decimal.Round(value, scale.Value) == value));
            return errors.ContainsKey(name) ? 0 : value;
        }

        DateTimeOffset Date(string name)
        {
            Require(name, DateTimeOffset.TryParseExact(Read(name), ["yyyy-MM-dd'T'HH:mmzzz", "yyyy-MM-dd'T'HH:mm:sszzz"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
                && value.Offset == TimeSpan.FromHours(3) && value.Second == 0, "Укажите время по Москве с точностью до минуты.");
            return value;
        }

        var symbol = Read("symbol").ToUpperInvariant();
        Require("symbol", Regex.IsMatch(symbol, @"\A[A-Z0-9]{1,16}USDT\z"));
        Require("side", Read("side") is "LONG" or "SHORT");
        Require("margin", Read("margin") == ResearchContract.Margin);
        var start = Date("start");
        var end = Date("end");
        Require("end", end > start, "Окончание должно быть позже начала.");
        var deposit = Number("deposit", .01m, scale: 2);
        var capital = Number("capital", .01m, scale: 2);
        Require("capital", capital >= deposit, "Капитал должен покрывать депозит.");
        return new(symbol, Read("side"), start, end, deposit, capital, (int)Number("leverage", 1, 5, 0),
            (int)Number("reinvest", 0, 100, 0), Number("gain"), Number("loss"), Number("sensitivity", 0, 100));
    }
}
