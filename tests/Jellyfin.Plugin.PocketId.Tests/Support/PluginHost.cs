using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Pictures;
using Jellyfin.Plugin.PocketId.Scim;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Testing;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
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
    public const string GroupId = "group-family";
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

    public PocketIdClient PocketId => _app.Services.GetRequiredService<PocketIdClient>();

    public PictureCopier Pictures => _app.Services.GetRequiredService<PictureCopier>();

    public static async Task<PluginHost> StartAsync(bool setUp = true, string? damagedState = null, Version? jellyfin = null)
    {
        var host = new PluginHost { Issuer = await FakeOidcIssuer.StartAsync() };
        host.Jellyfin.Version = jellyfin ?? host.Jellyfin.Version;
        host.Issuer.Groups = new[] { "other", Group };
        host.Issuer.Username = "alice";
        host.Issuer.SessionId = "sid-1";
        if (damagedState is not null)
        {
            await File.WriteAllTextAsync(host._folder.StateFile, damagedState);
        }

        host.Jellyfin.PictureFolder = Path.Combine(Path.GetDirectoryName(host._folder.StateFile)!, "users");
        host.Store = host._folder.OpenStore();
        host.PublicUrl = await LocalPort.StartAsync(host.StartServerAsync);
        if (setUp)
        {
            host.Configure(s => s);
        }

        return host;
    }

    private async Task StopServerAsync()
    {
        // Disposing alone does not wait for it, but Jellyfin does when it stops.
        await Pictures.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        await _app.DisposeAsync();
    }

    private async Task StartServerAsync(string address)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(Log);
        // Only what the plugin writes: Jellyfin's own logging is searched in the lab.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
        builder.WebHost.UseUrls(address);
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.AddSingleton(Store);
        builder.Services.AddSingleton<IJellyfinServer>(Jellyfin);
        ServiceRegistrator.AddCore(builder.Services);
        builder.Services.AddSingleton(Jellyfin);
        builder.Services.AddControllers().AddApplicationPart(typeof(Plugin).Assembly)
            .AddApplicationPart(typeof(PluginHost).Assembly);
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TokenHandler>("Test", null);
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policies.RequiresElevation, p => p.RequireRole("Administrator"));
        _app = builder.Build();
        // As behind a proxy on this computer, so that a test can say where a browser is.
        _app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor });
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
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
            ScimGroupId = GroupId,
        }),
    });

    /// <summary>Turns SCIM on and returns a Pocket ID that knows the token.</summary>
    public FakePocketIdSync NewSync() => new(this, _app.Services.GetRequiredService<ScimAccess>().CreateToken());

    /// <summary>Stops the server and starts it again with what is in the file, as after a crash.</summary>
    public async Task RestartAsync()
    {
        await StopServerAsync();
        Store = _folder.OpenStore();
        await StartServerAsync(PublicUrl);
        await Accounts.RecoverAsync();
    }

    public void FailWrites() => _folder.FailWrites();

    public void AllowWrites() => _folder.AllowWrites();

    public TestBrowser NewBrowser() => new(this);

    public async ValueTask DisposeAsync()
    {
        await StopServerAsync();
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
