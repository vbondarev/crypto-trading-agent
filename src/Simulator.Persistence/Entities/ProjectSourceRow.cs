namespace Simulator.Persistence.Entities;

internal sealed record ProjectSourceRow(string Symbol, string Asset, string Url, string Host, string Format,
    string Proof, string Status, long? LastSuccess, string? ChannelId = null);
