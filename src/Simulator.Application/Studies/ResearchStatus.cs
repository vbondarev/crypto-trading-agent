using System.Text.Json.Serialization;

namespace Simulator.Application.Studies;

[JsonConverter(typeof(JsonStringEnumConverter<ResearchStatus>))]
internal enum ResearchStatus
{
    [JsonStringEnumMemberName("Подготовка данных")]
    Preparing,
    [JsonStringEnumMemberName("Недостаточно данных")]
    MissingData,
    [JsonStringEnumMemberName("Запуск координатора")]
    Starting,
    [JsonStringEnumMemberName("Анализ")]
    Analysis,
    [JsonStringEnumMemberName("Восстановление")]
    Recovery,
    [JsonStringEnumMemberName("Завершено")]
    Completed,
    [JsonStringEnumMemberName("Ошибка")]
    Error,
    [JsonStringEnumMemberName("Отменено")]
    Cancelled,
    [JsonStringEnumMemberName("Проверка пройдена")]
    Checked,
    [JsonStringEnumMemberName("Рынок завершён")]
    MarketReady,
}
