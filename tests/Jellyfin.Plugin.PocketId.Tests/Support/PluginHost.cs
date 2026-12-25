using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Testing;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>
/// The plugin's real controllers and services behind a real web server on localhost, with a fake
/// Jellyfin and a fake issuer that can misbehave.
/// </summary>
internal sealed class PluginHost : IAsyncDisposable
{
    public const string Group = "jellyfin-users";
    public const string ApiKey = "an-api-key";

    private readonly TestFolder _folder = new();
    private WebApplication _app = null!;

    public FakeJellyfin Jellyfin { get; } = new();

    public TestClock Clock { get; } = new();

    public LogCollector Log { get; } = new();

    public FakeOidcIssuer Issuer { get; private set; } = null!;

    public string PublicUrl { get; private set; } = string.Empty;

    public StateStore Store { get; private set; } = null!;

    public AccountService Accounts => _app.Services.GetRequiredService<AccountService>();

    public static async Task<PluginHost> StartAsync(bool setUp = true, string? damagedState = null)
    {
        var host = new PluginHost { Issuer = await FakeOidcIssuer.StartAsync() };
        host.Issuer.Groups = new[] { "other", Group };
        host.Issuer.Username = "alice";
        host.Issuer.SessionId = "sid-1";
        if (damagedState is not null)
        {
            await File.WriteAllTextAsync(host._folder.StateFile, damagedState);
        }

        host.Store = host._folder.OpenStore();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(host.Log);
        // Only what the plugin writes: Jellyfin's own logging is searched in the lab.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<TimeProvider>(host.Clock);
        builder.Services.AddSingleton(host.Store);
        builder.Services.AddSingleton<IJellyfinServer>(host.Jellyfin);
        ServiceRegistrator.AddCore(builder.Services);
        builder.Services.AddSingleton(host.Jellyfin);
        builder.Services.AddControllers().AddApplicationPart(typeof(Plugin).Assembly);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TokenHandler>("Test", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policies.RequiresElevation, p => p.RequireRole("Administrator"));
        host._app = builder.Build();
        host._app.UseAuthentication();
        host._app.UseAuthorization();
        host._app.MapControllers();
        await host._app.StartAsync();
        host.PublicUrl = $"http://localhost:{new Uri(host._app.Urls.Single()).Port}";
        if (setUp)
        {
            host.Configure(s => s);
        }

        return host;
    }

    public void Configure(Func<PocketIdSettings, PocketIdSettings> change) => Store.Update(s => s with
    {
        Settings = change(new PocketIdSettings
        {
            PublicUrl = PublicUrl,
            IssuerUrl = Issuer.Issuer,
            ClientId = Issuer.ClientId,
            ClientSecret = Issuer.ClientSecret,
            GroupName = Group,
        }),
    });

    public TestBrowser NewBrowser() => new(this);

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await Issuer.DisposeAsync();
        _folder.Dispose();
    }

    /// <summary>Gives the same claims as Jellyfin's own handler.</summary>
    private sealed class TokenHandler(
        FakeJellyfin jellyfin, IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var token = Request.Headers["X-Emby-Token"].ToString();
            var isKey = token == ApiKey;
            var user = !isKey && jellyfin.UserOfToken(token) is { } id ? jellyfin.Find(id) : null;
            if (!isKey && user is null)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            Claim[] claims =
            [
                new(ClaimTypes.Role, isKey || user!.IsAdministrator ? "Administrator" : "User"),
                new("Jellyfin-UserId", (user?.Id ?? Guid.Empty).ToString("N")),
                new("Jellyfin-Token", token),
            ];
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }
}

/// <summary>Keeps everything that is logged, with exceptions.</summary>
internal sealed class LogCollector : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> _lines = new();

    public string Text => string.Join('\n', _lines);

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _lines.Enqueue($"{formatter(state, exception)} {exception}");

    public void Dispose()
    {
    }
}
