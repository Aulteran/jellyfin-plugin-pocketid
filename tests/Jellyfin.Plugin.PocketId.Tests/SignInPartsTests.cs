using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>The small parts of the sign-in that need no server.</summary>
public sealed class SignInPartsTests
{
    private readonly TestClock _clock = new();

    [Fact]
    public void A_pending_value_works_once()
    {
        var store = new PendingStore<string>(_clock, TimeSpan.FromMinutes(1), 10);
        store.Add("key", "value");
        Assert.Null(store.Take("KEY"));
        Assert.Null(store.Take(null));
        Assert.Null(store.Take(string.Empty));
        Assert.Equal("value", store.Take("key"));
        Assert.Null(store.Take("key"));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void A_pending_value_expires_and_is_forgotten()
    {
        var store = new PendingStore<string>(_clock, TimeSpan.FromMinutes(1), 10);
        store.Add("old", "value");
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(store.Take("old"));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void The_oldest_pending_value_goes_when_it_is_full()
    {
        var store = new PendingStore<string>(_clock, TimeSpan.FromMinutes(1), 3);
        for (var i = 0; i < 5; i++)
        {
            store.Add($"key-{i}", $"value-{i}");
        }

        Assert.Equal(3, store.Count);
        Assert.Null(store.Take("key-1"));
        Assert.Equal("value-2", store.Take("key-2"));
        Assert.Equal("value-4", store.Take("key-4"));
    }

    [Fact]
    public async Task Only_one_of_many_simultaneous_requests_gets_a_value()
    {
        var store = new PendingStore<string>(_clock, TimeSpan.FromMinutes(1), 10);
        store.Add("key", "value");
        var taken = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => store.Take("key"))));
        Assert.Single(taken, t => t is not null);
    }

    [Theory]
    [InlineData("/web/", "/web/")]
    [InlineData("/web/#/details?id=1", "/web/#/details?id=1")]
    [InlineData("/web/index.html?a=b#/home", "/web/index.html?a=b#/home")]
    [InlineData(null, "/web/")]
    [InlineData("", "/web/")]
    [InlineData("/", "/web/")]
    [InlineData("/web", "/web/")]
    [InlineData("/webhooks/", "/web/")]
    [InlineData("web/", "/web/")]
    [InlineData("//example.org/web/", "/web/")]
    [InlineData("///example.org", "/web/")]
    [InlineData("/\\example.org", "/web/")]
    [InlineData("/web/\\..\\..\\x", "/web/")]
    [InlineData("https://example.org/web/", "/web/")]
    [InlineData("javascript:alert(1)", "/web/")]
    [InlineData("@example.org/web/", "/web/")]
    [InlineData(".example.org/web/", "/web/")]
    [InlineData("/web/../Users/Me", "/web/")]
    [InlineData("/web/%2e%2e/Users/Me", "/web/")]
    [InlineData("/web/a/../../../x", "/web/")]
    [InlineData("/web/\r\nSet-Cookie: a=b", "/web/")]
    [InlineData("/web/\t/x", "/web/")]
    public void Return_addresses_stay_in_the_web_client(string? requested, string expected)
    {
        foreach (var origin in new[] { "https://example.com", "https://example.com/jellyfin" })
        {
            Assert.Equal(origin + expected, ReturnUrl.Create(Settings(origin), requested));
        }
    }

    [Theory]
    [InlineData("https://example.com/jellyfin", "__Host-PocketId", true)]
    [InlineData("http://localhost:8096", "PocketId", false)]
    public void Cookies_are_as_strict_as_the_address_allows(string address, string name, bool secure)
    {
        var context = new DefaultHttpContext();
        var value = BrowserCookies.Set(
            context.Response, Settings(address), BrowserCookies.SignIn, SameSiteMode.Lax, TimeSpan.FromMinutes(10));
        var cookie = context.Response.Headers.SetCookie.ToString();
        Assert.StartsWith($"{name}={value}; ", cookie, StringComparison.Ordinal);
        Assert.Contains("; max-age=600", cookie, StringComparison.Ordinal);
        Assert.Contains("; path=/", cookie, StringComparison.Ordinal);
        Assert.Contains("; samesite=lax", cookie, StringComparison.Ordinal);
        Assert.Contains("; httponly", cookie, StringComparison.Ordinal);
        Assert.DoesNotContain("domain", cookie, StringComparison.Ordinal);
        Assert.Equal(secure, cookie.Contains("; secure", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_on_pages_is_encoded()
    {
        var response = new DefaultHttpContext().Response;
        var page = Pages.ConfirmLink(response, Settings("https://example.com"), "ticket", "<script>alert(1)</script>", "\"><img src=x>");
        Assert.DoesNotContain("<script>alert", page.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", page.Content, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)", page.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe", response.Headers.ContentSecurityPolicy.ToString(), StringComparison.Ordinal);
    }

    private static PocketIdSettings Settings(string publicUrl) => new()
    {
        PublicUrl = publicUrl,
        IssuerUrl = "https://id.example.com",
        ClientId = "client",
        ClientSecret = "secret",
        GroupName = "group",
    };
}
