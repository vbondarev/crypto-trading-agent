using System.Text.Json;
using Incursa.OpenAI.Codex;

namespace Simulator.WebApi.Integrations;

internal sealed class CodexProfile(string directory) : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new(TimeSpan.FromMinutes(15));
    private Task<string?>? confirmation;
    private CodexChatGptDeviceCodeLoginHandle? handle;
    public string Home => directory;

    public CodexClient Client { get; } = new(new CodexClientOptions
    {
        BackendSelection = CodexBackendSelection.AppServer,
        Environment = new Dictionary<string, string> { ["CODEX_HOME"] = directory },
        RawConfigOverrides = ["forced_login_method=\"chatgpt\"", "cli_auth_credentials_store=\"file\"",
            "approval_policy=\"never\"", "sandbox_mode=\"read-only\"", "web_search=\"disabled\"",
            "features.shell_tool=false", "features.multi_agent=false"],
    });

    public async Task<LoginState> Begin()
    {
        await Client.InitializeAsync();
        handle = await Client.StartChatGptDeviceCodeLoginAsync(stop.Token);
        var url = new Uri(handle.VerificationUrl);
        if (url.Scheme != "https" || url.Host is not ("auth.openai.com" or "chatgpt.com"))
        {
            throw new InvalidDataException();
        }

        confirmation = Confirm(handle, stop.Token);
        return new(Url: url.AbsoluteUri, Code: handle.UserCode);
    }

    private async Task<string?> Confirm(CodexChatGptDeviceCodeLoginHandle login, CancellationToken token)
    {
        var result = await login.WaitAsync(token);
        return result.Success && result.LoginId == login.LoginId ? await Identity(token) : null;
    }

    public async Task<string?> Identity(CancellationToken token)
    {
        var account = await Client.GetAccountAsync(true, token);
        if (!string.Equals(account.Account?.Type, "chatgpt", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        using var file = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Home, "auth.json"), token));
        return ConfirmedOwner.Read(file.RootElement);
    }

    public async Task<LoginState?> Poll()
    {
        if (confirmation is not { IsCompleted: true })
        {
            return new();
        }

        return await confirmation is { } owner ? new LoginState(owner) : null;
    }

    public ValueTask DisposeAsync() => Close(false);
    internal ValueTask SignOut() => Close(true);

    private async ValueTask Close(bool signOut)
    {
        await stop.CancelAsync();
        if (handle != null && confirmation is { IsCompleted: false })
        {
            try
            {
                await handle.CancelAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                // Закрываем изолированный клиент даже при потере связи.
            }
        }

        if (signOut && (confirmation == null || (confirmation.IsCompletedSuccessfully && confirmation.Result != null)))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                await Client.LogoutAsync(timeout.Token);
            }
            catch (Exception)
            {
                // Отзыв доступа к приложению не зависит от ответа завершившегося процесса.
            }
        }

        await Client.DisposeAsync();
        stop.Dispose();
    }
}
