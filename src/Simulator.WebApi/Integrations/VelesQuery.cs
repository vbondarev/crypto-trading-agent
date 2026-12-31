namespace Simulator.WebApi.Integrations;

internal sealed record VelesQuery(string Kind, long? Id = null, int Page = 0, Guid? Group = null)
{
    internal (string Name, object Arguments) Operation()
    {
        if (Page < 0 || Page != 0 && Kind is not ("presets" or "tests" or "archive") ||
            (Group != null) != (Kind == "group") || Group == Guid.Empty ||
            (Id != null) != (Kind is "bot" or "test" or "statistics" or "preset") || Id <= 0)
        {
            throw new InvalidDataException();
        }
        return Kind switch
        {
            "catalog" => ("list_bot_conditions", new { }),
            "signals" => ("list_available_signals", new { }),
            "templates" => ("list_settings_templates", new { }),
            "conditions" => ("list_condition_templates", new { }),
            "presets" => ("list_presets", new { page = Page }),
            "preset" => ("get_preset", new { id = Id }),
            "bot" => ("get_bot", new { id = Id }),
            "tests" => ("list_backtests", new { page = Page, size = 20 }),
            "test" => ("get_backtest", new { id = Id }),
            "statistics" => ("get_backtest_statistics", new { id = Id, profitType = "NET" }),
            "group" => ("get_group_backtest_statistics", new { groupId = Group.ToString() }),
            "archive" => ("search_backtest_archive", new { page = Page, size = 20 }),
            "exchanges" => ("list_exchanges", new { }),
            _ => throw new NotSupportedException(),
        };
    }
}
