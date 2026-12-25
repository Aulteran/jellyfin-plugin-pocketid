using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>
/// Plays the part of a person's browser at Pocket ID. It signs in with a one-time access token from
/// the admin API, so no passkey is needed.
/// </summary>
public sealed class PocketIdBrowser(Lab lab) : IDisposable
{
    private readonly HttpClient _http = new(new LocalhostCookies(), disposeHandler: true);

    /// <summary>Signs in to Pocket ID.</summary>
    /// <param name="userId">The Pocket ID user ID.</param>
    /// <returns>A task.</returns>
    public async Task SignInAsync(string userId)
    {
        var created = await lab.PocketIdAsync(
            HttpMethod.Post, $"/admin/users/{userId}/one-time-access-token", new { ttl = "5m" });
        using var response = await _http.PostAsJsonAsync(
            $"{lab.PocketIdUrl}/api/one-time-access-token", new { token = created!["token"]!.GetValue<string>() });
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Signs out of Pocket ID by ending this browser's own session, and no other browser's.</summary>
    /// <returns>A task.</returns>
    public async Task SignOutAsync()
    {
        var sessions = await _http.GetFromJsonAsync<JsonNode>($"{lab.PocketIdUrl}/api/sessions");
        var list = sessions as JsonArray ?? (JsonArray)sessions!["data"]!;
        foreach (var session in list.Where(s => s!["current"]!.GetValue<bool>()))
        {
            using var response = await _http.DeleteAsync(
                new Uri($"{lab.PocketIdUrl}/api/sessions/{session!["id"]!.GetValue<string>()}"));
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Takes back the person's consent for the app, as on Pocket ID's page "My apps".</summary>
    /// <returns>A task.</returns>
    public async Task RevokeAppAsync()
    {
        using var response = await _http.DeleteAsync(new Uri($"{lab.PocketIdUrl}/api/users/me/authorized-clients/{lab.ClientId}"));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Opens an authorization address and follows Pocket ID until it returns to the app.</summary>
    /// <param name="authorizeUrl">The address the app sends the browser to.</param>
    /// <returns>The app's callback address with the code and state. It has not been opened.</returns>
    /// <exception cref="InvalidOperationException">Pocket ID refused the sign-in.</exception>
    public async Task<Uri> AuthorizeAsync(string authorizeUrl)
    {
        var next = new Uri(authorizeUrl);
        for (var step = 0; step < 10; step++)
        {
            using var response = await _http.GetAsync(next);
            if (response.Headers.Location is not { } location)
            {
                throw new InvalidOperationException($"Pocket ID answered {(int)response.StatusCode} instead of redirecting.");
            }

            next = new Uri(next, location);
            var query = QueryHelpers.ParseQuery(next.Query);
            if (next.GetLeftPart(UriPartial.Authority) != lab.PocketIdUrl)
            {
                return next;
            }

            if (next.AbsolutePath == "/interaction/error")
            {
                throw new InvalidOperationException($"Pocket ID refused the sign-in: {query["error"]}");
            }

            if (next.AbsolutePath == "/interaction")
            {
                next = await CompleteInteractionAsync(query["interaction"].ToString());
            }
        }

        throw new InvalidOperationException("Pocket ID kept redirecting.");
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    // What the consent page does when the person presses the button.
    private async Task<Uri> CompleteInteractionAsync(string id)
    {
        var address = $"{lab.PocketIdUrl}/api/oidc/interactions/{id}";
        var interaction = await _http.GetFromJsonAsync<JsonNode>(address);
        while (true)
        {
            var step = interaction!["currentStep"]?.GetValue<string>();
            if (step is not ("consent" or "select_account"))
            {
                throw new InvalidOperationException($"Pocket ID asked for the step '{step}'.");
            }

            using var response = await _http.PostAsJsonAsync($"{address}/complete", new { step });
            response.EnsureSuccessStatusCode();
            var answer = await response.Content.ReadFromJsonAsync<JsonNode>();
            if (answer!["redirectUrl"]?.GetValue<string>() is { Length: > 0 } redirect)
            {
                return new Uri(new Uri(lab.PocketIdUrl), redirect);
            }

            interaction = answer["interaction"];
        }
    }

    /// <summary>
    /// Pocket ID marks its cookies Secure. Browsers still send those to http://localhost, but .NET's
    /// CookieContainer does not, so this keeps them itself.
    /// </summary>
    private sealed class LocalhostCookies() : DelegatingHandler(Lab.CreateHandler())
    {
        private readonly Dictionary<string, string> _cookies = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var pair in values.Select(v => v.Split(';')[0].Split('=', 2)))
                {
                    _cookies[pair[0]] = pair[1];
                }
            }

            return response;
        }
    }
}
