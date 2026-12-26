namespace Simulator.Application.Storage.Repositories;

internal sealed record MarketPageStamp(long Edge, byte[] Digest, int Bytes);
