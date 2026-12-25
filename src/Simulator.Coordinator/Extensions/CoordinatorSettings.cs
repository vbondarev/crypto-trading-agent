using Incursa.OpenAI.Codex;
using static Simulator.Hosting.Extensions.SettingsExtensions;

namespace Simulator.Coordinator.Extensions;

internal static class CoordinatorSettings
{
    internal static void AddCoordinatorSettings(this IServiceCollection services, IConfiguration settings, IConfiguration environment)
    {
        services.AddJournalOptions(settings, environment, "coordinator");
        services.StartupOptions<CodexOptions>().Bind(settings.GetSection("Codex"))
            .Configure(o =>
            {
                o.Interrupt = Seconds(settings["Codex:InterruptSeconds"]);
                o.Completion = Seconds(settings["Codex:CompletionSeconds"]);
                o.Home = environment["CODEX_HOME"];
                o.Simulated = environment["CODEX_SIMULATION"] == "1";
            })
            .Validate(o => o.Simulated || !string.IsNullOrWhiteSpace(o.Home), "CODEX_HOME — требуется каталог для сеанса Codex.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.CoordinatorModel) && o.CoordinatorModel.Trim() == o.CoordinatorModel
                && !o.CoordinatorModel.Any(char.IsControl), "Codex:CoordinatorModel — укажите имя модели без внешних пробелов и управляющих символов.")
            .Validate(o => Enum.GetNames<CodexReasoningEffort>().Any(name => name.ToLowerInvariant() == o.CoordinatorReasoningEffort),
                "Codex:CoordinatorReasoningEffort — требуется строковое значение уровня рассуждения.")
            .Validate(o => Address(o.McpAddress, "web", 8081), "Codex:McpAddress — нужен внутренний адрес MCP на порту 8081.")
            .Validate(o => o.Interrupt > TimeSpan.Zero, "Codex:InterruptSeconds — недопустимый интервал.")
            .Validate(o => o.Completion > TimeSpan.Zero, "Codex:CompletionSeconds — недопустимый интервал.");
    }
}
