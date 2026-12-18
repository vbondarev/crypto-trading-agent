namespace Simulator.WebApi.Configuration;

internal sealed class InvalidSetting(string key, string reason) : Exception($"{key} — {reason}.");
