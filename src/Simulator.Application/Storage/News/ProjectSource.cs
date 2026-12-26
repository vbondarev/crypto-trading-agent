namespace Simulator.Application.Storage.News;

internal sealed record ProjectSource(string Symbol, string Asset, string Url, string Host, string Format,
    string Proof, string Status, long? LastSuccess);
