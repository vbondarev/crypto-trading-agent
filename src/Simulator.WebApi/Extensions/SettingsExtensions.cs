using static Simulator.Hosting.Extensions.SettingsExtensions;

namespace Simulator.WebApi.Extensions;

internal static class WebSettings
{
    internal static void AddWebSettings(this IServiceCollection services, IConfiguration settings, IConfiguration environment)
    {
        services.AddJournalOptions(settings, environment, "web");
        services.AddPostgresOptions(settings, "Application", web: true);
        services.AddStorageOptions(settings, environment, web: true);
        services.StartupOptions<StructureOptions>().Bind(settings.GetSection("Structure"), o => o.ErrorOnUnknownConfiguration = true)
            .Validate(o => o.Reversals.SequenceEqual(StructureOptions.TurnGrid), "Для v7 нужны пороги разворота 0,5 / 1 / 2 / 3 / 5% по порядку.")
            .Validate(o => o.Valid, "Structure — проверьте масштабы, окно, период, множитель и непустые списки различных положительных допусков, глубин, целых горизонтов, расстояний и пар весов.");
        services.StartupOptions<SearchSettings>().Bind(settings.GetSection("Research"), o => o.ErrorOnUnknownConfiguration = true)
            .Validate(o => o.Parallelism > 0, "Research:Parallelism должен быть положительным.");
        AddCoordinatorOptions(services, settings);
        AddWorkerOptions(services, settings);
        AddCacheOptions(services, settings, environment);
        services.StartupOptions<NewsOptions>().Bind(settings.GetSection("News"), o => o.ErrorOnUnknownConfiguration = true)
            .Validate(o => o.Valid, "News — проверьте обязательные параметры, диапазоны и соотношение лимитов.");
    }

    private static void AddCoordinatorOptions(IServiceCollection services, IConfiguration settings)
    {
        services.StartupOptions<CoordinatorOptions>().Bind(settings.GetSection("Coordinator"))
            .Configure(o => o.Timeout = Seconds(settings["Coordinator:TimeoutSeconds"]))
            .Validate(o => Address(o.Address, "coordinator"), "Coordinator:Address — требуется внутренний адрес coordinator или локальный адрес.")
            .Validate(o => o.Timeout > TimeSpan.Zero, "Coordinator:TimeoutSeconds — недопустимый интервал.");
    }

    private static void AddWorkerOptions(IServiceCollection services, IConfiguration settings)
    {
        services.StartupOptions<ResearchWorkerOptions>()
            .Configure(o => o.Poll = TimeSpan.FromMilliseconds(Number(settings["ResearchWorker:PollMilliseconds"])))
            .Validate(o => o.Poll > TimeSpan.Zero, "ResearchWorker:PollMilliseconds — недопустимый интервал.");
    }

    private static void AddCacheOptions(IServiceCollection services, IConfiguration settings, IConfiguration environment)
    {
        services.StartupOptions<CandleCacheOptions>().Bind(settings.GetSection("CandleCache")).Configure(o =>
        {
            o.InContainer = environment["DOTNET_RUNNING_IN_CONTAINER"] == "true";
            // Ошибка необязательного бюджета отключает только хранение блоков.
            if (settings["CandleCache:Percent"] is { } value)
            {
                o.Percent = int.TryParse(value, out var percent) && percent is >= 0 and <= 100 ? percent : 0;
            }
        });
    }
}
