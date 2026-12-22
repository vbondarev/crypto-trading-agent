namespace Simulator.Application.Storage;

internal sealed record ProjectSourceRow(string Symbol, string Asset, string Url, string Host, string Format,
    string Proof, string Status, long? LastSuccess);
