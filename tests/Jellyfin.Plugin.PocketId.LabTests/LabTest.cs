using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Base for tests that need the running lab. The output is the evidence in docs/ASSUMPTIONS.md.</summary>
public abstract class LabTest(ITestOutputHelper output) : IDisposable
{
    protected const string ProbeProvider = "Jellyfin.Plugin.PocketId.Probe.ProbeAuthenticationProvider";

    protected Lab Lab { get; } = Lab.Open();

    protected string ProbeUrl => $"{Lab.JellyfinUrl}/PocketIdProbe";

    public void Dispose()
    {
        Lab.Dispose();
        GC.SuppressFinalize(this);
    }

    protected void Evidence(string text) => output.WriteLine($"EVIDENCE {text}");

    protected static string Text(JsonNode? node) => node!.GetValue<string>();

    protected static string NewName(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Creates a Jellyfin user, optionally tied to an authentication provider.</summary>
    protected async Task<(string Name, string Password, string Id)> CreateJellyfinUserAsync(string admin, string? provider)
    {
        var (name, password) = (NewName("lab-probe"), Guid.NewGuid().ToString());
        var user = await Lab.JellyfinAsync(HttpMethod.Post, "/Users/New", new { Name = name, Password = password }, admin);
        var id = Text(user!["Id"]);
        if (provider is not null)
        {
            var policy = user["Policy"]!.DeepClone();
            policy["AuthenticationProviderId"] = provider;
            await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy, admin);
        }

        return (name, password, id);
    }

    protected Task DeleteJellyfinUserAsync(string admin, string id) =>
        Lab.JellyfinAsync(HttpMethod.Delete, $"/Users/{id}", null, admin);
}
