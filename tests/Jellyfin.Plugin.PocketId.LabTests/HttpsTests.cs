using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Signs in through a proxy that puts HTTPS in front of Jellyfin, as most real servers have one.</summary>
[Trait("Lab", "Plugin")]
public class HttpsTests(ITestOutputHelper output) : HttpsTest(output)
{
    [Fact]
    public Task Signing_in_works_over_HTTPS() => CheckHttpsAsync(string.Empty);
}

/// <summary>Base for tests that sign in through the proxy.</summary>
public abstract class HttpsTest(ITestOutputHelper output) : SignInTest(output)
{
    protected async Task CheckHttpsAsync(string basePath)
    {
        var address = Lab.HttpsUrl + basePath;
        await SetPublicUrlAsync(address);
        try
        {
            var person = await CreatePersonAsync();
            using var browser = await OpenBrowserAsync(person.Id, publicUrl: address);

            // GoAsync also checks that Pocket ID sends the browser back to this address.
            var (status, page) = await browser.GoAsync("?returnUrl=%2Fweb%2F%23%2Fhome");
            Assert.True(status == HttpStatusCode.OK, page);
            foreach (var origin in new[] { Lab.JellyfinUrl, "https://example.com", "null" })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await browser.CompleteAsync(page, origin)).Status);
            }

            var (completed, body) = await browser.CompleteAsync(page);
            Assert.True(completed == HttpStatusCode.OK, body.ToJsonString());
            Assert.Equal(address + "/web/#/home", Text(body["returnUrl"]));
            var me = await Lab.JellyfinAsync(HttpMethod.Get, "/Users/Me", null, Text(body["accessToken"]));
            Assert.Equal(person.Name, Text(me!["Name"]));

            // Linking one's own account goes the same way with one more cookie.
            var user = await CreateJellyfinUserAsync(await Lab.JellyfinAdminTokenAsync(), null);
            using var login = await Lab.JellyfinLoginAsync(user.Name, user.Password);
            using var linking = await OpenBrowserAsync((await CreatePersonAsync()).Id, publicUrl: address);
            var token = Text(JsonNode.Parse(await login.Content.ReadAsStringAsync())!["AccessToken"]);
            Assert.Equal(address + "/PocketId/start?link=true", await linking.BeginLinkAsync(token));
            var confirm = (await linking.GoAsync("?link=true")).Body;
            Assert.Equal(HttpStatusCode.BadRequest, (await linking.CompleteAsync(confirm)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await linking.CompleteAsync(confirm, password: Guid.NewGuid().ToString())).Status);
            Assert.Equal(HttpStatusCode.OK, (await linking.CompleteAsync(confirm, password: user.Password)).Status);
            Assert.Equal(user.Id, (await linking.SignInAsync()).UserId);

            // An Android app that hands over to a browser has one cookie of its own.
            using var app = new JellyfinBrowser(Lab, publicUrl: address);
            app.BeAndroidApp();
            var link = HandOverTests.Link((await app.OpenAsync(address + "/PocketId/start")).Body);
            Assert.StartsWith(address + "/PocketId/start?handover=", link, StringComparison.Ordinal);
            var (_, asked) = await browser.GoToAsync(link);
            Assert.Equal("approved", Text((await browser.PostAsync("/PocketId/handover/approve", new { ticket = HandOverTests.Ticket(asked) })).Body["state"]));
            var waited = (await app.PostAsync("/PocketId/handover/wait", new { })).Body;
            Assert.Equal(HttpStatusCode.OK, (await app.CompleteTicketAsync(Text(waited["ticket"]))).Status);

            // A browser takes a __Host- cookie only with Secure, with the path "/" and without a domain. The test's does not check that.
            var cookies = browser.SetCookies.Concat(linking.SetCookies).Concat(app.SetCookies).Select(c => c.Split("; ")).ToList();
            Assert.All(cookies, c =>
            {
                var attributes = c.Skip(1).Select(a => a.ToLowerInvariant()).ToList();
                Assert.StartsWith("__Host-PocketId", c[0], StringComparison.Ordinal);
                Assert.Contains("secure", attributes);
                Assert.Contains("httponly", attributes);
                Assert.Contains("path=/", attributes);
                Assert.DoesNotContain(attributes, a => a.StartsWith("domain", StringComparison.Ordinal));
            });
            var set = cookies.Where(c => !c[0].EndsWith('='))
                .Select(c => (Name: c[0].Split('=')[0], Site: c.Single(a => a.StartsWith("samesite=", StringComparison.Ordinal))[9..])).ToList();
            Assert.Contains(set, c => c.Name.StartsWith("__Host-PocketId-", StringComparison.Ordinal) && c.Site == "lax");
            Assert.Contains(("__Host-PocketId", "strict"), set);
            Assert.Contains(("__Host-PocketIdLink", "strict"), set);
            Assert.Contains(("__Host-PocketIdWait", "strict"), set);
            Evidence($"over HTTPS {(basePath.Length == 0 ? "without a base path" : "below " + basePath)}: signed in and linked with the password, not without one or with a wrong one, {cookies.Count} cookies are __Host- and Secure, other origins refused, returned to {body["returnUrl"]}");
        }
        finally
        {
            await SetPublicUrlAsync(Lab.JellyfinUrl);
        }
    }
}
