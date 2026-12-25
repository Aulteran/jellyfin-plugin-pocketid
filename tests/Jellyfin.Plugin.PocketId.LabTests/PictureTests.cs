using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Profile pictures from the real Pocket ID in the real Jellyfin.</summary>
[Trait("Lab", "Plugin")]
public class PictureTests(ITestOutputHelper output) : SignInTest(output)
{
    // PNG files of 8 by 8 pixels in one colour.
    private const string Red = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR42mM4ISeHFTEMLQkAkL9BAc9woTwAAAAASUVORK5CYII=";
    private const string Blue = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR42mOQkzuBFTEMLQkAO79BAQ68oXkAAAAASUVORK5CYII=";
    private const string Green = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR42mOQWyCHFTEMLQkAfgM3AcWMNBIAAAAASUVORK5CYII=";

    [Fact]
    public async Task A_picture_changed_in_Pocket_ID_appears_after_the_next_sign_in()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, _) = await SignInAsync(browser);
        var initials = await WaitForPictureAsync(userId, null);
        Assert.Equal(await PocketIdPictureAsync(person.Id), await File.ReadAllBytesAsync(Assert.Single(OwnFiles(userId))));

        await SetPocketIdPictureAsync(person.Id, Red);
        await SignInAsync(browser);
        var red = await WaitForPictureAsync(userId, initials);
        var stored = await File.ReadAllBytesAsync(await WaitForOneFileAsync(userId, await PocketIdPictureAsync(person.Id)));
        Assert.Equal(await PocketIdPictureAsync(person.Id), stored);
        var (type, shown) = await JellyfinPictureAsync(userId);
        Assert.StartsWith("image/", type, StringComparison.Ordinal);
        Assert.NotEmpty(shown);

        await SignInAsync(browser);
        await SetPocketIdPictureAsync(person.Id, Blue);
        await SignInAsync(browser);
        await WaitForPictureAsync(userId, red);
        await WaitForOneFileAsync(userId, await PocketIdPictureAsync(person.Id));
        Evidence($"picture: initials, then two changes in Pocket ID, each in Jellyfin after the next sign-in as {type}; one file left");
    }

    [Fact]
    public async Task A_picture_set_by_hand_is_kept()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, token) = await SignInAsync(browser);
        var ours = await WaitForPictureAsync(userId, null);

        await UploadAsync(userId, Green, token);
        var own = await PictureTagAsync(userId);
        Assert.NotEqual(ours, own);
        await SetPocketIdPictureAsync(person.Id, Red);
        await SignInAsync(browser);
        // The plugin's own file goes when it has seen the picture that was set by hand.
        await WaitAsync(() => OwnFiles(userId).Length == 0);
        await SettleAsync();
        Assert.Equal(own, await PictureTagAsync(userId));
        Evidence("picture set by hand over the plugin's: kept after a change in Pocket ID and a sign-in; the plugin's file is gone");
    }

    [Fact]
    public async Task A_deleted_picture_stays_away_until_Pocket_ID_has_another()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, token) = await SignInAsync(browser);
        await WaitForPictureAsync(userId, null);
        // The plugin looks at the picture again before it writes down that it is there.
        var state = Assert.Single(Directory.EnumerateFiles(Lab.Data, "state.json", SearchOption.AllDirectories));
        await WaitAsync(() => JsonNode.Parse(File.ReadAllText(state))!["Pictures"]!.AsArray()
            .Any(p => Guid.Parse(Text(p!["UserId"])) == Guid.Parse(userId)));

        await Lab.JellyfinAsync(HttpMethod.Delete, $"/UserImage?userId={userId}", null, token);
        Assert.Empty(OwnFiles(userId));
        await SignInAsync(browser);
        await SettleAsync();
        Assert.Null(await PictureTagAsync(userId));

        await SetPocketIdPictureAsync(person.Id, Red);
        await SignInAsync(browser);
        await WaitForPictureAsync(userId, null);
        Evidence("picture deleted in Jellyfin: stays away after a sign-in, and a new one from Pocket ID appears");
    }

    [Fact]
    public async Task Pocket_ID_sends_one_address_for_every_picture()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var claims = await IdTokenAsync(browser);
        Assert.Equal($"{Lab.PocketIdUrl}/api/users/{person.Id}/profile-picture.png", Text(claims["picture"]));
        await SetPocketIdPictureAsync(person.Id, Red);
        Assert.Equal(Text(claims["picture"]), Text((await IdTokenAsync(browser))["picture"]));

        using var response = await Lab.Http.GetAsync(Text(claims["picture"]) + "?skipCache=1");
        Assert.Equal(("image/png", true), (response.Content.Headers.ContentType!.MediaType, response.Headers.CacheControl!.NoStore));
        Evidence("ID token picture: <issuer>/api/users/<sub>/profile-picture.png, the same with and without an own picture; image/png, no-store with skipCache");
    }

    // The pictures of everybody who signed in in earlier tests come first, and each takes two seconds.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(100))
        {
            Assert.True(watch.Elapsed < Patience, "It did not happen.");
        }
    }

    /// <summary>Longer than the plugin needs to look again, so that nothing more is coming.</summary>
    private static Task SettleAsync() => Task.Delay(TimeSpan.FromSeconds(4));

    /// <summary>Signs in and uses the session at once, as a real client does. That makes Jellyfin save the user.</summary>
    private async Task<(string UserId, string Token)> SignInAsync(JellyfinBrowser browser)
    {
        var (userId, token) = await browser.SignInAsync();
        await Lab.JellyfinAsync(HttpMethod.Get, "/Users/Me", null, token);
        return (userId, token);
    }

    private async Task<string?> PictureTagAsync(string userId) => (await GetUserAsync(userId))["PrimaryImageTag"]?.GetValue<string>();

    private async Task<string> WaitForPictureAsync(string userId, string? old)
    {
        for (var watch = Stopwatch.StartNew(); ; await Task.Delay(200))
        {
            if (await PictureTagAsync(userId) is { } tag && tag != old)
            {
                return tag;
            }

            Assert.True(watch.Elapsed < Patience, "There is still no new picture.");
        }
    }

    private async Task<string> WaitForOneFileAsync(string userId, byte[] content)
    {
        await WaitAsync(() => OwnFiles(userId) is [var file] && File.ReadAllBytes(file).SequenceEqual(content));
        return OwnFiles(userId)[0];
    }

    private string[] OwnFiles(string userId) =>
        [.. Directory.EnumerateFiles(Lab.Data, $"pocketid-{Guid.Parse(userId):N}-*", SearchOption.AllDirectories)];

    private async Task<(string Type, byte[] Content)> JellyfinPictureAsync(string userId)
    {
        using var response = await Lab.Http.GetAsync($"{Lab.JellyfinUrl}/UserImage?userId={userId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (response.Content.Headers.ContentType!.MediaType!, await response.Content.ReadAsByteArrayAsync());
    }

    private Task<byte[]> PocketIdPictureAsync(string personId) =>
        Lab.Http.GetByteArrayAsync($"{Lab.PocketIdUrl}/api/users/{personId}/profile-picture.png?skipCache=1");

    private async Task SetPocketIdPictureAsync(string personId, string picture)
    {
        using var file = new ByteArrayContent(Convert.FromBase64String(picture));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent { { file, "file", "picture.png" } };
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/users/{personId}/profile-picture", form);
    }

    /// <summary>Uploads a picture as Jellyfin's own profile page does.</summary>
    private async Task UploadAsync(string userId, string picture, string token)
    {
        using var body = new ByteArrayContent(Encoding.ASCII.GetBytes(picture));
        body.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserImage?userId={userId}", body, token);
    }

    /// <summary>Takes the plugin's place at the end of a sign-in, to read the ID token that Pocket ID gives it.</summary>
    private async Task<JsonNode> IdTokenAsync(JellyfinBrowser browser)
    {
        var verifier = NewName("a-code-verifier-that-is-long-enough-for-the-rules");
        var redirect = $"{Lab.JellyfinUrl}/PocketId/callback";
        var callback = await browser.PocketId.AuthorizeAsync(QueryHelpers.AddQueryString($"{Lab.PocketIdUrl}/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = Lab.ClientId,
            ["response_type"] = "code",
            ["scope"] = "openid profile groups",
            ["redirect_uri"] = redirect,
            ["state"] = NewName("state"),
            ["nonce"] = NewName("nonce"),
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
        }));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = Lab.ClientId,
            ["client_secret"] = Lab.ClientSecret,
            ["redirect_uri"] = redirect,
            ["code_verifier"] = verifier,
            ["code"] = QueryHelpers.ParseQuery(callback.Query)["code"].ToString(),
        });
        using var response = await Lab.Http.PostAsync($"{Lab.PocketIdUrl}/api/oidc/token", form);
        var token = Text(JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id_token"]);
        return JsonNode.Parse(WebEncoders.Base64UrlDecode(token.Split('.')[1]))!;
    }
}
