using System.Text.Json.Serialization;

namespace Simulator.Application.Studies;

[JsonConverter(typeof(JsonStringEnumConverter<CoordinatorStatus>))]
internal enum CoordinatorStatus
{
    [JsonStringEnumMemberName("stopping")]
    Stopping,
    [JsonStringEnumMemberName("stopped")]
    Stopped,
    [JsonStringEnumMemberName("running")]
    Running,
    [JsonStringEnumMemberName("login")]
    Login,
    [JsonStringEnumMemberName("lost")]
    Lost,
    [JsonStringEnumMemberName("done")]
    Done,
    [JsonStringEnumMemberName("limit")]
    Limit,
    [JsonStringEnumMemberName("retry")]
    Retry,
    [JsonStringEnumMemberName("failed")]
    Failed,
}
