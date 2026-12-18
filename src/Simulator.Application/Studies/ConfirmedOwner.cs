using System.Text.Json;
using Simulator.Application.Storage;

namespace Simulator.Application.Studies;

internal static class ConfirmedOwner
{
    // Только из приватного каталога процесса CLI после подтверждения входа, не из HTTP.
    internal static string? Read(JsonElement file)
    {
        if (!file.TryGetProperty("tokens", out var tokens) ||
            !tokens.TryGetProperty("account_id", out var account) ||
            !tokens.TryGetProperty("id_token", out var token) ||
            token.GetString()?.Split('.') is not [_, var payload, _])
        {
            return null;
        }

        var encoded = payload.Replace('-', '+').Replace('_', '/');
        using var document = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        if (!document.RootElement.TryGetProperty("https://api.openai.com/auth", out var claims) ||
            !claims.TryGetProperty("chatgpt_account_id", out var workspace) ||
            !(claims.TryGetProperty("chatgpt_user_id", out var user) || claims.TryGetProperty("user_id", out user)) ||
            string.IsNullOrWhiteSpace(user.GetString()) || string.IsNullOrWhiteSpace(workspace.GetString()) ||
            workspace.GetString() != account.GetString())
        {
            return null;
        }

        return ResearchStore.Hash(JsonSerializer.Serialize(new[] { user.GetString(), workspace.GetString() }));
    }
}
