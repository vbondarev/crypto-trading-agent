namespace Simulator.Hosting.Configuration;

internal sealed class InvalidSetting(string key, string reason) : Exception($"{key} — {reason}.");
