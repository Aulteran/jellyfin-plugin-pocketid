using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Tests;

public sealed class SettingsRulesTests
{
    private static readonly SettingsInput Good = new(
        "https://example.com/jellyfin/", "https://id.example.com/", "client", "the-secret", "jellyfin-users", null);

    [Fact]
    public void Good_settings_are_tidied()
    {
        Assert.True(SettingsRules.TryCreate(Good, null, out var settings, out var problems));
        Assert.Empty(problems);
        Assert.Equal("https://example.com/jellyfin", settings.PublicUrl);
        Assert.Equal("https://example.com", settings.PublicOrigin);
        Assert.Equal("https://id.example.com", settings.IssuerUrl);
        Assert.True(settings.IsHttps);
    }

    [Theory]
    [InlineData("http://localhost:8096", true)]
    [InlineData("http://127.0.0.1:8096", true)]
    [InlineData("HTTPS://EXAMPLE.com:443/a/b-c", true)]
    [InlineData("http://example.com", false)]
    [InlineData("http://localhost.example.com", false)]
    [InlineData("http://127.0.0.2", false)]
    [InlineData("http://192.0.2.1", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("example.com", false)]
    [InlineData("/jellyfin", false)]
    [InlineData("https://user:password@example.com", false)]
    [InlineData("https://example.com?a=b", false)]
    [InlineData("https://example.com#a", false)]
    [InlineData("https://example.com/a b", false)]
    [InlineData("https://example.com/a//b", false)]
    [InlineData("https://example.com/\"onload", false)]
    [InlineData("https://example.com\\@example.org", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Addresses_are_checked(string? address, bool allowed)
    {
        Assert.Equal(allowed, SettingsRules.TryCreate(Good with { PublicUrl = address }, null, out _, out var problems));
        Assert.Equal(!allowed, problems.ContainsKey("publicUrl"));
        Assert.Equal(allowed, SettingsRules.TryCreate(Good with { IssuerUrl = address }, null, out _, out problems));
        Assert.Equal(!allowed, problems.ContainsKey("issuerUrl"));
    }

    [Fact]
    public void Every_other_field_is_needed()
    {
        foreach (var bad in new[] { null, string.Empty, " ", " padded ", "line\nbreak", new string('a', 5000) })
        {
            var input = Good with { ClientId = bad, ClientSecret = bad, GroupName = bad };
            Assert.False(SettingsRules.TryCreate(input, null, out var settings, out var problems));
            Assert.Null(settings);
            Assert.Equal(["clientId", "clientSecret", "groupName"], problems.Keys.Order());
        }
    }

    [Fact]
    public void The_stored_secret_is_kept_only_for_the_same_client()
    {
        Assert.True(SettingsRules.TryCreate(Good, null, out var stored, out _));
        var again = Good with { ClientSecret = null, GroupName = "other" };
        Assert.True(SettingsRules.TryCreate(again, stored, out var changed, out _));
        Assert.Equal("the-secret", changed.ClientSecret);

        // Otherwise someone with an administrator's session could have the secret sent to a server of theirs.
        Assert.False(SettingsRules.TryCreate(again with { IssuerUrl = "https://id.example.org" }, stored, out _, out var problems));
        Assert.Equal("clientSecret", Assert.Single(problems).Key);
        Assert.False(SettingsRules.TryCreate(again with { ClientId = "other" }, stored, out _, out _));
    }

    [Fact]
    public void The_recovery_administrator_can_be_replaced_but_not_cleared()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.True(SettingsRules.TryCreate(Good with { RecoveryAdminId = first }, null, out var stored, out _));
        Assert.True(SettingsRules.TryCreate(Good, stored, out var kept, out _));
        Assert.Equal(first, kept.RecoveryAdminId);
        Assert.True(SettingsRules.TryCreate(Good with { RecoveryAdminId = second }, stored, out var replaced, out _));
        Assert.Equal(second, replaced.RecoveryAdminId);
    }

    [Fact]
    public void The_secret_is_not_in_any_text()
    {
        Assert.False(SettingsRules.TryCreate(Good with { ClientSecret = " the-secret", PublicUrl = "the-secret" }, null, out _, out var problems));
        Assert.DoesNotContain(problems.Values, p => p.Contains("the-secret", StringComparison.Ordinal));
        Assert.True(SettingsRules.TryCreate(Good, null, out var settings, out _));
        Assert.DoesNotContain("the-secret", settings.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("the-secret", Good.ToString(), StringComparison.Ordinal);
    }
}
