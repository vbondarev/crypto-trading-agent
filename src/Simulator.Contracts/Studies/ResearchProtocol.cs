using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Simulator.Contracts.Studies;

internal static class ResearchProtocol
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static string ContextText(Research run) => JsonSerializer.Serialize(run.Context(), Json);
}
