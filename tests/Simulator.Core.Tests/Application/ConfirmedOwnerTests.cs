using System.Text.Json;
using Xunit;
using Simulator.Application.Studies;

namespace Simulator.Core.Tests.Application;

public sealed class ConfirmedOwnerTests
{
    [Fact]
    public void IdentityRequiresBothParts()
    {
        var owner = Read("one", "team");
        Assert.NotNull(owner);
        Assert.Equal(owner, Read("one", "team"));
        Assert.NotEqual(owner, Read("two", "team"));
        Assert.NotEqual(owner, Read("one", "another"));
        Assert.Null(Read(null, "team"));
        Assert.Null(Read("one", null));
        Assert.Null(Read("one", "team", "different"));
        Assert.Null(ConfirmedOwner.Read(JsonSerializer.SerializeToElement(new { })));
    }

    private static string? Read(string? user, string? team, string? account = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["https://api.openai.com/auth"] = new { chatgpt_user_id = user, chatgpt_account_id = team },
        };
        var body = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(claims)).TrimEnd('=');
        return ConfirmedOwner.Read(JsonSerializer.SerializeToElement(new
        {
            tokens = new { account_id = account ?? team, id_token = $"test.{body}.test" },
        }));
    }
}
