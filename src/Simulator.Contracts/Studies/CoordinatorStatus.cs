using System.Text.Json.Serialization;

namespace Simulator.Contracts.Studies;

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
    [JsonStringEnumMemberName("modelUnavailable")]
    ModelUnavailable,
    [JsonStringEnumMemberName("failed")]
    Failed,
}
