namespace Simulator.WebApi.Integrations;

internal sealed record LoginState(string? Owner = null, string? Url = null, string? Code = null);
