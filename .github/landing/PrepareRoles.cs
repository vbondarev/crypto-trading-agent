#:sdk Microsoft.NET.Sdk.Web
#:property EnableDefaultContentItems=false
#:property TargetFramework=net11.0
#:property PublishAot=false
#:property DisableImplicitFrameworkReferences=false
#:property ImplicitUsings=enable

using System.Text.Json;
using Microsoft.Extensions.Options;

// Only the local launcher runs this program. No secret value is passed in argv.
try
{
    if (args.Length != 2) { return 1; }
    var source = args[0];
    var output = args[1];
    await using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
    if (stream.Length > 16384) { return 1; }
    using var file = await JsonDocument.ParseAsync(stream, new() { MaxDepth = 3 });
    var root = file.RootElement;
    CheckKeys(root, "Application", "Migrations", "Bls", "Fred");
    stream.Position = 0;
    var configuration = new ConfigurationBuilder().AddJsonStream(stream).Build();
    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddOptions<LocalCredentials>().Bind(configuration, o => o.ErrorOnUnknownConfiguration = true)
        .Validate(o => o.Application != null && o.Migrations != null);
    using var host = builder.Build();
    var settings = host.Services.GetRequiredService<IOptions<LocalCredentials>>().Value;
    var app = ReadPair(root.GetProperty("Application"), settings.Application);
    var owner = ReadPair(root.GetProperty("Migrations"), settings.Migrations);
    if (app["Username"] == owner["Username"] || app["Password"] == owner["Password"]) { return 1; }
    var web = new Dictionary<string,string>(app);
    foreach (var key in new[] { "Bls", "Fred" })
    {
        if (root.TryGetProperty(key, out var element)) { web.Add(key, Required(element)); }
    }
    await Write("owner", owner);
    await Write("app", app);
    await Write("web", web);
    return 0;

    async Task Write(string name, Dictionary<string,string> projection)
    {
        await using var stream = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 4096, FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, projection);
    }
}
catch (Exception)
{
    Console.Error.WriteLine("Invalid local credentials or protected directory.");
    return 1;
}

static string Required(JsonElement value)
{
    string? text = value.GetString();
    if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')) { throw new InvalidDataException(); }
    return text;
}

static Dictionary<string,string> ReadPair(JsonElement pair, Login login)
{
    CheckKeys(pair, "Username", "Password");
    var name = Required(pair.GetProperty("Username"));
    if (name != login.Username || Required(pair.GetProperty("Password")) != login.Password)
    {
        throw new InvalidDataException();
    }
    if (System.Text.Encoding.UTF8.GetByteCount(name) > 63) { throw new InvalidDataException(); }
    return new() { ["Username"] = name, ["Password"] = Required(pair.GetProperty("Password")) };
}

static void CheckKeys(JsonElement item, params string[] allowed)
{
    var seen = new HashSet<string>();
    foreach (var prop in item.EnumerateObject())
    {
        if (!allowed.Contains(prop.Name) || !seen.Add(prop.Name)) { throw new InvalidDataException(); }
    }
}


internal sealed class LocalCredentials
{
    public Login Application { get; set; } = null!;
    public Login Migrations { get; set; } = null!;
    public string? Bls { get; set; }
    public string? Fred { get; set; }
}

internal sealed class Login
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
