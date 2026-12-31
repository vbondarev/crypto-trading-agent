namespace Simulator.Application.Studies;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SearchPhase>))]
internal enum SearchPhase { Available, Queued, Running, Done, Failed, Cancelled, Waiting }
