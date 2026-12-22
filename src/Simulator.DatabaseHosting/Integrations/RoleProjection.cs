using System.Text.Json;

namespace Simulator.DatabaseHosting.Integrations;

// Сервису доступна только его проекция. Общий файл не является провайдером конфигурации хоста.
internal sealed class RoleProjection
{
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Bls { get; set; }
    public string? Fred { get; set; }

    internal static async Task<RoleProjection> ReadAsync(PostgresOptions options, CancellationToken token)
    {
        try
        {
            if (options.OpenProjection == null)
            {
                if (!OperatingSystem.IsWindows())
                {
                    throw new InvalidDataException();
                }
                return await LocalCredentials.ReadAsync(options, token);
            }
            await using var input = options.OpenProjection();
            if (input.CanSeek && input.Length > 16384)
            {
                throw new InvalidDataException();
            }
            using var document = await JsonDocument.ParseAsync(input, new() { MaxDepth = 2 }, token);
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in document.RootElement.EnumerateObject())
            {
                if (item.Name is not ("Username" or "Password") &&
                    !(options.Web && item.Name is "Bls" or "Fred"))
                {
                    throw new InvalidDataException();
                }
                var value = item.Value.GetString();
                if (string.IsNullOrWhiteSpace(value) || value.Contains('\0') || !values.TryAdd(item.Name, value))
                {
                    throw new InvalidDataException();
                }
            }
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            var services = new ServiceCollection();
            services.AddOptions<RoleProjection>().Bind(configuration)
                .Validate(o => o.Username != null && o.Password != null);
            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<RoleProjection>>().Value;
        }
        catch (Exception ex) when (ex is
                                       IOException or
                                       FormatException or
                                       ArgumentException or
                                       System.Security.SecurityException or
                                       JsonException or
                                       UnauthorizedAccessException or
                                       InvalidOperationException or
                                       InvalidDataException or
                                       Microsoft.Extensions.Options.OptionsValidationException)
        {
            throw new InvalidSetting($"Postgres:{options.Role}", "недоступна или повреждена проекция учётных данных");
        }
    }
}
