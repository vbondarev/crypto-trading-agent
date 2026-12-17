using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Simulator.Application.Storage;

internal sealed record Minute(string Symbol, long Opened, long Closed, long Available,
    decimal? Open, decimal? High, decimal? Low, decimal? Close, decimal? Volume, string Source);
